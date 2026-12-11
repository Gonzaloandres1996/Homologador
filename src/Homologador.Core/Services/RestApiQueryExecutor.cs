using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Homologador.Core.DTOs;

namespace Homologador.Core.Services;

/// <summary>
/// Extracts tabular rows from paginated REST API endpoints (CommandType = 2 / AuthType = 2).
/// Supports HTTP Basic Authentication, custom User-Agent (required by Cloudflare WAF),
/// gzip compression, Limite/Offset pagination, and both "data" (array) and "json" (envelope) formats.
/// </summary>
public sealed class RestApiQueryExecutor : IExternalQueryExecutor
{
    public const int RestApiCommandType = 2;
    public const int HttpBasicAuthType = 2;

    private const int DefaultPageSize = 50_000;
    private const int MaxApiPageSize = 100_000;
    private const string DefaultFormat = "data";
    private const string DefaultUserAgent = "Homologador-DDC/1.0";

    private readonly HttpMessageHandler? _handlerOverride;

    public RestApiQueryExecutor(HttpMessageHandler? handlerOverride = null)
    {
        _handlerOverride = handlerOverride;
    }

    public async Task<QueryExtractResultDto> ExecuteExtractAsync(
        DataSourceConnectDto dataSource,
        int commandType,
        string commandText,
        IReadOnlyDictionary<string, (string SqlType, object? Value)> parameters,
        int maxRows = 100_000,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(dataSource.Server))
        {
            throw new InvalidOperationException("La URL base de la API externa (Server) es obligatoria.");
        }

        if (string.IsNullOrWhiteSpace(dataSource.Database))
        {
            throw new InvalidOperationException("El parámetro Empresa (Database) es obligatorio para consultar la API.");
        }

        if (string.IsNullOrWhiteSpace(commandText))
        {
            throw new InvalidOperationException("El dataset de la API (CommandText / Datos) es obligatorio.");
        }

        var sw = Stopwatch.StartNew();
        var formato = GetStringParam(parameters, "Formato", DefaultFormat);
        var userAgent = GetStringParam(parameters, "UserAgent", DefaultUserAgent);
        var pageSize = Math.Clamp(GetIntParam(parameters, "Limite", DefaultPageSize), 1, MaxApiPageSize);
        if (maxRows > 0 && pageSize > maxRows)
        {
            pageSize = maxRows;
        }

        using var http = CreateHttpClient(dataSource, userAgent);
        var rows = new List<Dictionary<string, object?>>();
        var columnOrder = new List<string>();
        var seenColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var offset = 0;

        while (rows.Count < maxRows)
        {
            var currentLimit = Math.Min(pageSize, maxRows - rows.Count);
            var url = BuildRequestUrl(dataSource.Server, dataSource.Database, commandText.Trim(), formato, currentLimit, offset);

            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);

            if (!response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadAsStringAsync(ct);
                throw BuildHttpException(response.StatusCode, url, body);
            }

            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            var pageElements = ExtractRowElements(doc.RootElement);

            if (pageElements.Count == 0)
            {
                break;
            }

            foreach (var elem in pageElements)
            {
                var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                foreach (var prop in elem.EnumerateObject())
                {
                    if (seenColumns.Add(prop.Name))
                    {
                        columnOrder.Add(prop.Name);
                    }

                    row[prop.Name] = ConvertJsonElement(prop.Value);
                }

                rows.Add(row);
                if (rows.Count >= maxRows)
                {
                    break;
                }
            }

            if (pageElements.Count < currentLimit)
            {
                break;
            }

            offset += pageElements.Count;
        }

        sw.Stop();

        var columns = columnOrder
            .Select(name => new ColumnSchemaDto(
                Name: name,
                SqlType: "nvarchar",
                DotNetType: "Object",
                IsNullable: true,
                ColumnSize: null))
            .ToList();

        return new QueryExtractResultDto(
            TotalRows: rows.Count,
            Columns: columns,
            Rows: rows,
            DurationMs: sw.ElapsedMilliseconds
        );
    }

    private HttpClient CreateHttpClient(DataSourceConnectDto dataSource, string userAgent)
    {
        HttpClient http;
        if (_handlerOverride != null)
        {
            http = new HttpClient(_handlerOverride, disposeHandler: false);
        }
        else
        {
            var handler = new HttpClientHandler
            {
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
                AllowAutoRedirect = false,
                UseCookies = false
            };
            http = new HttpClient(handler, disposeHandler: true);
        }

        http.Timeout = TimeSpan.FromSeconds(Math.Max(dataSource.ConnectionTimeout, 30));
        http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        http.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);

        if (dataSource.AuthType == HttpBasicAuthType)
        {
            if (string.IsNullOrEmpty(dataSource.DecryptedUsername) || string.IsNullOrEmpty(dataSource.DecryptedPassword))
            {
                http.Dispose();
                throw new InvalidOperationException("Faltan credenciales Basic Auth para consultar la API externa.");
            }

            var token = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{dataSource.DecryptedUsername}:{dataSource.DecryptedPassword}"));
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", token);
        }

        return http;
    }

    private static string BuildRequestUrl(
        string baseUrl,
        string empresa,
        string datos,
        string formato,
        int limite,
        int offset)
    {
        var separator = baseUrl.Contains('?', StringComparison.Ordinal) ? "&" : "?";
        return $"{baseUrl}{separator}Empresa={Uri.EscapeDataString(empresa.Trim())}" +
               $"&Datos={Uri.EscapeDataString(datos)}" +
               $"&Formato={Uri.EscapeDataString(formato)}" +
               $"&Limite={limite}&Offset={offset}";
    }

    private static List<JsonElement> ExtractRowElements(JsonElement root)
    {
        JsonElement arrayElem;
        if (root.ValueKind == JsonValueKind.Array)
        {
            arrayElem = root;
        }
        else if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("data", out var dataProp) &&
                 dataProp.ValueKind == JsonValueKind.Array)
        {
            arrayElem = dataProp;
        }
        else
        {
            throw new InvalidOperationException("La API devolvió un formato JSON no reconocido (se esperaba un arreglo o propiedad 'data').");
        }

        var list = new List<JsonElement>();
        foreach (var item in arrayElem.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Object)
            {
                list.Add(item);
            }
        }

        return list;
    }

    private static object? ConvertJsonElement(JsonElement element)
    {
        return element.ValueKind switch
        {
            JsonValueKind.Null or JsonValueKind.Undefined => null,
            JsonValueKind.String => element.GetString()?.Trim(),
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Number => ConvertJsonNumber(element),
            _ => element.GetRawText()
        };
    }

    private static object ConvertJsonNumber(JsonElement element)
    {
        if (element.TryGetInt64(out var l))
        {
            return l;
        }

        if (element.TryGetDecimal(out var dec))
        {
            return dec;
        }

        return element.GetDouble();
    }

    private static string GetStringParam(
        IReadOnlyDictionary<string, (string SqlType, object? Value)> parameters,
        string name,
        string fallback)
    {
        if (parameters.TryGetValue(name, out var entry) && entry.Value != null)
        {
            var s = entry.Value.ToString()?.Trim();
            if (!string.IsNullOrEmpty(s))
            {
                return s;
            }
        }

        return fallback;
    }

    private static int GetIntParam(
        IReadOnlyDictionary<string, (string SqlType, object? Value)> parameters,
        string name,
        int fallback)
    {
        if (parameters.TryGetValue(name, out var entry) && entry.Value != null &&
            int.TryParse(entry.Value.ToString()?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            return parsed;
        }

        return fallback;
    }

    private static InvalidOperationException BuildHttpException(HttpStatusCode status, string url, string body)
    {
        var snippet = string.IsNullOrWhiteSpace(body)
            ? string.Empty
            : body.Length > 240 ? body[..240] : body;

        var reason = status switch
        {
            HttpStatusCode.Unauthorized => "Credenciales Basic Auth rechazadas por la API (HTTP 401).",
            HttpStatusCode.Forbidden => "Acceso bloqueado por WAF/Cloudflare (HTTP 403). Verifique el header User-Agent.",
            HttpStatusCode.NotFound => "Combinación Empresa/Datos no encontrada en la API (HTTP 404, sensible a mayúsculas).",
            HttpStatusCode.BadRequest => "Parámetros inválidos en la consulta a la API (HTTP 400).",
            _ => $"La API devolvió HTTP {(int)status}."
        };

        return new InvalidOperationException(string.IsNullOrWhiteSpace(snippet)
            ? $"{reason} URL: {url}"
            : $"{reason} Detalle: {snippet}");
    }
}

using Homologador.Core.DTOs;

namespace Homologador.Core.Services;

/// <summary>
/// Routes query extraction to either SQL Server (ExternalQueryExecutor)
/// or REST API (RestApiQueryExecutor) according to CommandType / AuthType.
/// </summary>
public sealed class CompositeQueryExecutor : IExternalQueryExecutor
{
    private readonly IExternalQueryExecutor _sqlExecutor;
    private readonly IExternalQueryExecutor _restExecutor;

    public CompositeQueryExecutor(
        IExternalQueryExecutor? sqlExecutor = null,
        IExternalQueryExecutor? restExecutor = null)
    {
        _sqlExecutor = sqlExecutor ?? new ExternalQueryExecutor();
        _restExecutor = restExecutor ?? new RestApiQueryExecutor();
    }

    public Task<QueryExtractResultDto> ExecuteExtractAsync(
        DataSourceConnectDto dataSource,
        int commandType,
        string commandText,
        IReadOnlyDictionary<string, (string SqlType, object? Value)> parameters,
        int maxRows = 100_000,
        CancellationToken ct = default)
    {
        if (commandType == RestApiQueryExecutor.RestApiCommandType ||
            dataSource.AuthType == RestApiQueryExecutor.HttpBasicAuthType)
        {
            return _restExecutor.ExecuteExtractAsync(dataSource, commandType, commandText, parameters, maxRows, ct);
        }

        return _sqlExecutor.ExecuteExtractAsync(dataSource, commandType, commandText, parameters, maxRows, ct);
    }
}

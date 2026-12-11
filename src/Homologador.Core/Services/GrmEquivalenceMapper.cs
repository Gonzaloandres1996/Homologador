using Homologador.Core.DTOs;

namespace Homologador.Core.Services;

public sealed record GrmEquivalenceRow(int IdParametro, string Parametro, string Valor);

public static class GrmEquivalenceMapper
{
    private static readonly Dictionary<int, string> KnownGroupNames = new()
    {
        [1] = "Especies",
        [2] = "Esponjas",
        [3] = "Polvo Tierra",
        [4] = "Tratamiento",
        [5] = "Nota Pedicelo"
    };

    private static readonly int[] DefaultRequiredLookupIds = [1, 2, 3, 4];

    public static int ParameterIdForLookup(int lookupId) => lookupId > 0
        ? lookupId + 1
        : throw new InvalidOperationException($"Lookup {lookupId} no es valido.");

    public static ExecutionContextDto WithLookups(
        ExecutionContextDto context, IReadOnlyList<GrmEquivalenceRow> equivalences)
    {
        var required = context.Rules.Where(rule => rule.LookupTableId.HasValue)
            .Select(rule => rule.LookupTableId!.Value).Distinct().ToArray();
        return context with { Lookups = ToLookupTables(equivalences, required) };
    }

    public static IReadOnlyList<LookupTableDto> ToLookupTables(
        IReadOnlyList<GrmEquivalenceRow> equivalences, IReadOnlyList<int>? required = null)
    {
        required ??= DefaultRequiredLookupIds
            .Concat(equivalences
                .Where(row => row.IdParametro >= 2)
                .Select(row => row.IdParametro - 1))
            .Distinct()
            .OrderBy(id => id)
            .ToArray();
        var lookups = new List<LookupTableDto>();
        foreach (var lookupId in required)
        {
            var parameterId = ParameterIdForLookup(lookupId);
            var groupName = KnownGroupNames.TryGetValue(lookupId, out var known)
                ? known
                : $"Equivalencia {parameterId}";

            var rows = equivalences.Where(row => row.IdParametro == parameterId).ToArray();
            if (rows.Length == 0)
                throw new InvalidOperationException(
                    $"GRM no devolvio el grupo requerido {groupName} (idParametro={parameterId}).");

            var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var entries = new List<LookupEntryDto>(rows.Length);
            foreach (var row in rows)
            {
                if (string.IsNullOrWhiteSpace(row.Parametro)
                    || string.IsNullOrWhiteSpace(row.Valor)
                    || !keys.Add(row.Parametro.Trim()))
                    throw new InvalidOperationException($"GRM devolvio equivalencias invalidas para {groupName}.");
                entries.Add(new LookupEntryDto(entries.Count + 1, row.Parametro, row.Valor, null));
            }
            lookups.Add(new LookupTableDto(lookupId, groupName, groupName, null, entries));
        }
        return lookups;
    }
}

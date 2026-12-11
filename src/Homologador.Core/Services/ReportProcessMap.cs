namespace Homologador.Core.Services;

public readonly record struct ReportProcess(
    int ReportId, int MappingPipelineId, int TipoProceso,
    string Codigo, string Name, string Description);

public static class ReportProcessMap
{
    public static IReadOnlyList<ReportProcess> All { get; } =
    [
        new(1, 1, 2, "0001", "Calidad Andinexia", "Carga de calidad Andinexia"),
        new(2, 3, 1, "0003", "Recepciones 26-10", "Mapeo hacia formato SAP con columnas reales de DAIA"),
        new(3, 2, 3, "0002", "Pipeline SAP Producción", "Mapeo hacia formato SAP con columnas reales de DAIA")
    ];

    public static ReportProcess ForReport(int reportId) => TryForReport(reportId, out var process)
        ? process
        : throw new InvalidOperationException($"El reporte {reportId} no tiene proceso V3 configurado.");

    public static bool TryForReport(int reportId, out ReportProcess process)
    {
        switch (reportId)
        {
            case 1: process = All[0]; return true;
            case 2: process = All[1]; return true;
            case 3: process = All[2]; return true;
            default: process = default; return false;
        }
    }

    public static int ProcessForArea(string? targetArea) => targetArea switch
    {
        "Recepción" => 1,
        "Calidad" => 2,
        "Producción" => 3,
        _ => throw new InvalidOperationException($"El área '{targetArea}' no tiene tipo de proceso GRM configurado.")
    };

    public static string AreaForProcess(int tipoProceso) => tipoProceso switch
    {
        1 => "Recepción",
        2 => "Calidad",
        3 => "Producción",
        _ => throw new InvalidOperationException($"El tipo de proceso {tipoProceso} no es válido.")
    };

    public static ReportProcess ForPipeline(int pipelineId) => pipelineId switch
    {
        1 => All[0],
        2 => All[2],
        3 => All[1],
        _ => throw new InvalidOperationException($"El pipeline {pipelineId} no tiene proceso V3 configurado.")
    };
}

using System.Windows.Input;
using EvtxViewer.Core;
using EvtxViewer.Services;

namespace EvtxViewer.ViewModels;

public sealed class AnalysisItemViewModel
{
    internal AnalysisItemViewModel(
        string id,
        string displayName,
        int count,
        AnalysisPresetSelection? selection,
        ICommand selectCommand)
    {
        Id = id;
        DisplayName = displayName;
        Count = count;
        Selection = selection;
        SelectCommand = selectCommand;
    }

    public string Id { get; }
    public string DisplayName { get; }
    public int Count { get; }
    public string Display => $"{DisplayName} ({Count:N0})";
    public ICommand SelectCommand { get; }
    internal AnalysisPresetSelection? Selection { get; }
}

public sealed class AnalysisBarViewModel
{
    internal AnalysisBarViewModel(string label, int count, double percent)
    {
        Label = label;
        Count = count;
        Percent = percent;
    }

    public string Label { get; }
    public int Count { get; }
    public double Percent { get; }
}

public sealed class DetectedSecurityProductViewModel
{
    internal DetectedSecurityProductViewModel(
        string id,
        string name,
        string kind,
        int eventCount,
        AnalysisPresetSelection? selection,
        IReadOnlyList<string> evidenceChannels,
        IReadOnlyList<string> evidenceProviders)
    {
        Id = id;
        Name = name;
        Kind = kind;
        StateDisplay = "Evidencia no log";
        SignatureDisplay = "Providers e canais do arquivo ou log ativo";
        EventCount = eventCount;
        HasEvents = eventCount > 0;
        Selection = selection;
        EvidenceChannels = evidenceChannels;
        EvidenceProviders = evidenceProviders;
    }

    internal DetectedSecurityProductViewModel(
        SecurityProductInfo product,
        int eventCount = 0)
    {
        Id = product.ProfileId ?? product.Kind.ToString().ToLowerInvariant() + ":" + product.Name;
        Name = product.Name;
        Kind = product.Kind == SecurityProductKind.Antivirus ? "Antivirus" : "Firewall";
        StateDisplay = product.State switch
        {
            SecurityProductState.On => "Ativo",
            SecurityProductState.Off => "Desativado",
            SecurityProductState.Snoozed => "Pausado",
            SecurityProductState.Expired => "Expirado",
            _ => "Estado desconhecido"
        };
        SignatureDisplay = product.Signature switch
        {
            SecuritySignatureState.UpToDate => "Assinatura atualizada",
            SecuritySignatureState.OutOfDate => "Assinatura desatualizada",
            SecuritySignatureState.NotApplicable => "Assinatura nao aplicavel",
            _ => "Assinatura desconhecida"
        };
        IsDefault = product.IsDefault;
        EventCount = eventCount;
        HasEvents = eventCount > 0;
        Selection = null;
        EvidenceChannels = Array.Empty<string>();
        EvidenceProviders = Array.Empty<string>();
    }

    public string Id { get; }
    public string Name { get; }
    public string Kind { get; }
    public string StateDisplay { get; }
    public string SignatureDisplay { get; }
    public bool IsDefault { get; }
    public int EventCount { get; }
    public bool HasEvents { get; }
    internal AnalysisPresetSelection? Selection { get; }
    internal IReadOnlyList<string> EvidenceChannels { get; }
    internal IReadOnlyList<string> EvidenceProviders { get; }
}

internal sealed record DetectedProtectionNode(
    string Key,
    string Name,
    string Description,
    AnalysisPresetSelection? Selection);

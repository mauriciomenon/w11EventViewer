namespace EvtxViewer.Core;

public sealed record EventMatchClause
{
    public IReadOnlySet<string>? LogNames { get; init; }
    public IReadOnlySet<string>? Providers { get; init; }
    public IReadOnlySet<int>? EventIds { get; init; }
    public IReadOnlyList<string>? MessageTerms { get; init; }
}

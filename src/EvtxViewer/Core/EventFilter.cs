using EvtxViewer.Models;

namespace EvtxViewer.Core;

/// <summary>
/// Predicado combinavel de filtro. Imutavel apos criacao.
/// Aplica AND de todos os criterios ativos. Logica pura (testavel).
/// </summary>
public sealed record EventFilter
{
    /// <summary>Texto livre (case-insensitive). Se vazio, nao filtra.</summary>
    public string SearchText { get; init; } = string.Empty;

    /// <summary>Texto a EXCLUIR (case-insensitive). Se vazio, nao exclui.</summary>
    public string ExcludeText { get; init; } = string.Empty;

    /// <summary>IDs exatos. Null ou vazio = nao filtra.</summary>
    public IReadOnlySet<int>? EventIds { get; init; }

    /// <summary>IDs a EXCLUIR (rejeita se o evento tem um destes IDs). Null = nao exclui.</summary>
    public IReadOnlySet<int>? ExcludeEventIds { get; init; }

    /// <summary>Severidades permitidas. Null = nao filtra.</summary>
    public IReadOnlySet<EventSeverity>? Severities { get; init; }

    /// <summary>Lista de providers (case-insensitive). Null = nao filtra.</summary>
    public IReadOnlySet<string>? Providers { get; init; }

    /// <summary>Inicio (inclusive). Null = sem limite inferior.</summary>
    public DateTime? FromTime { get; init; }

    /// <summary>Fim (inclusive). Null = sem limite superior.</summary>
    public DateTime? ToTime { get; init; }

    public bool IsEmpty =>
        string.IsNullOrWhiteSpace(SearchText)
        && string.IsNullOrWhiteSpace(ExcludeText)
        && (EventIds is null || EventIds.Count == 0)
        && (ExcludeEventIds is null || ExcludeEventIds.Count == 0)
        && Severities is null
        && (Providers is null || Providers.Count == 0)
        && FromTime is null
        && ToTime is null;

    public bool Matches(EventRecord e)
    {
        if (EventIds is { Count: > 0 } && !EventIds.Contains(e.EventId))
            return false;

        // Exclusao por ID: rejeita se o ID esta na lista de excluidos.
        if (ExcludeEventIds is { Count: > 0 } && ExcludeEventIds.Contains(e.EventId))
            return false;

        if (Severities is not null && !Severities.Contains(e.Severity))
            return false;

        if (Providers is { Count: > 0 }
            && !Providers.Contains(e.ProviderName, StringComparer.OrdinalIgnoreCase))
            return false;

        if (FromTime is { } from && e.TimeCreated < from)
            return false;

        if (ToTime is { } to && e.TimeCreated > to)
            return false;

        var searchText = SearchText.Trim();
        if (searchText.Length > 0)
        {
            // Contem busca: precisa achar em algum dos campos.
            if (!MatchesText(e, searchText))
                return false;
        }

        var excludeText = ExcludeText.Trim();
        if (excludeText.Length > 0)
        {
            // Nao contem: se achar em qualquer campo, rejeita.
            if (MatchesText(e, excludeText))
                return false;
        }

        return true;
    }

    /// <summary>True se o texto aparece em Provider/Message/XML (case-insensitive).</summary>
    internal static bool MatchesText(EventRecord e, string text)
    {
        return e.ProviderName.Contains(text, StringComparison.OrdinalIgnoreCase)
            || (e.Message?.Contains(text, StringComparison.OrdinalIgnoreCase) ?? false)
            || e.Xml.Contains(text, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Descricao legivel do filtro para a status bar.</summary>
    public string Description()
    {
        if (IsEmpty)
            return "sem filtro";

        var parts = new List<string>(6);
        if (EventIds is { Count: > 0 })
            parts.Add("ID=" + string.Join(",", EventIds.Order()));
        if (ExcludeEventIds is { Count: > 0 })
            parts.Add("ExclID=" + string.Join(",", ExcludeEventIds.Order()));
        if (Severities is not null)
            parts.Add(Severities.Count == 0
                ? "Level=(nenhum)"
                : "Level=" + string.Join(",", Severities.Select(s => s.ToString())));
        if (Providers is { Count: > 0 })
            parts.Add("Source=" + string.Join(",", Providers));
        if (FromTime is { } f)
            parts.Add("de>=" + f.ToString("yyyy-MM-dd HH:mm"));
        if (ToTime is { } t)
            parts.Add("ate<=" + t.ToString("yyyy-MM-dd HH:mm"));
        if (!string.IsNullOrWhiteSpace(SearchText))
            parts.Add("busca=\"" + SearchText.Trim() + "\"");
        if (!string.IsNullOrWhiteSpace(ExcludeText))
            parts.Add("NAOcontem=\"" + ExcludeText.Trim() + "\"");
        return string.Join(" AND ", parts);
    }

    /// <summary>Parse de "7103,4624" para set de IDs. Vazio/invalido = null.</summary>
    public static IReadOnlySet<int>? ParseIds(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;
        var ids = new HashSet<int>();
        foreach (var token in raw.Split(',', ';', ' '))
        {
            if (int.TryParse(token.Trim(), out var id) && id >= 0)
                ids.Add(id);
        }
        return ids.Count == 0 ? null : ids;
    }

    /// <summary>
    /// Filtra eventos mantendo apenas aqueles cujo EventId aparece >= minOccurrences vezes
    /// na colecao. Filtro pos-predicado (depende do todo, nao por-evento isolado).
    /// minOccurrences <= 0 nao filtra nada.
    /// </summary>
    public static IEnumerable<EventRecord> KeepIdsWithMinOccurrences(
        IEnumerable<EventRecord> events, int minOccurrences)
    {
        if (minOccurrences <= 0)
        {
            foreach (var e in events) yield return e;
            yield break;
        }

        // Primeira passagem: conta ocorrencias por ID.
        var counts = new Dictionary<int, int>();
        var materialized = events.ToList();
        foreach (var e in materialized)
            counts[e.EventId] = counts.GetValueOrDefault(e.EventId) + 1;

        // Segunda passagem: mantem apenas eventos cujo ID alcancou o minimo.
        foreach (var e in materialized)
            if (counts[e.EventId] >= minOccurrences)
                yield return e;
    }
}

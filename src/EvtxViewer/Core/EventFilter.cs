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

    /// <summary>IDs exatos. Null ou vazio = nao filtra.</summary>
    public IReadOnlySet<int>? EventIds { get; init; }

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
        && (EventIds is null || EventIds.Count == 0)
        && (Severities is null || Severities.Count == 0)
        && (Providers is null || Providers.Count == 0)
        && FromTime is null
        && ToTime is null;

    public bool Matches(EventRecord e)
    {
        if (EventIds is { Count: > 0 } && !EventIds.Contains(e.EventId))
            return false;

        if (Severities is { Count: > 0 } && !Severities.Contains(e.Severity))
            return false;

        if (Providers is { Count: > 0 }
            && !Providers.Contains(e.ProviderName, StringComparer.OrdinalIgnoreCase))
            return false;

        if (FromTime is { } from && e.TimeCreated < from)
            return false;

        if (ToTime is { } to && e.TimeCreated > to)
            return false;

        if (!string.IsNullOrEmpty(SearchText))
        {
            var needle = SearchText.AsSpan();
            // Busca em campos de alto valor primeiro; XML so se necessario.
            if (!e.ProviderName.Contains(SearchText, StringComparison.OrdinalIgnoreCase)
                && !(e.Message?.Contains(SearchText, StringComparison.OrdinalIgnoreCase) ?? false)
                && !e.Xml.AsSpan().Contains(needle, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Descricao legivel do filtro para a status bar.</summary>
    public string Description()
    {
        if (IsEmpty)
            return "sem filtro";

        var parts = new List<string>(6);
        if (EventIds is { Count: > 0 })
            parts.Add("ID=" + string.Join(",", EventIds.Order()));
        if (Severities is { Count: > 0 })
            parts.Add("Level=" + string.Join(",", Severities.Select(s => s.ToString())));
        if (Providers is { Count: > 0 })
            parts.Add("Source=" + string.Join(",", Providers));
        if (FromTime is { } f)
            parts.Add("de>=" + f.ToString("yyyy-MM-dd HH:mm"));
        if (ToTime is { } t)
            parts.Add("ate<=" + t.ToString("yyyy-MM-dd HH:mm"));
        if (!string.IsNullOrWhiteSpace(SearchText))
            parts.Add("busca=\"" + SearchText + "\"");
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
}

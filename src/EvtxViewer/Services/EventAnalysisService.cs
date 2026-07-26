using System.Globalization;
using EvtxViewer.Core;
using EvtxViewer.Storage;

namespace EvtxViewer.Services;

internal sealed class EventAnalysisService
{
    private const string GeneralCategoryId = "general";
    private const string GeneralCategoryName = "Eventos gerais";
    private readonly EventCache _cache;

    public EventAnalysisService(EventCache cache)
    {
        ArgumentNullException.ThrowIfNull(cache);
        _cache = cache;
    }

    public Task<EventAnalysisResult> AnalyzeAsync(
        CacheLoad load,
        EventQuerySpec currentQuery,
        AnalysisScope scope,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(load);
        ArgumentNullException.ThrowIfNull(currentQuery);
        return Task.Run(
            () => Analyze(load, currentQuery, scope, cancellationToken),
            cancellationToken);
    }

    private EventAnalysisResult Analyze(
        CacheLoad load,
        EventQuerySpec currentQuery,
        AnalysisScope scope,
        CancellationToken cancellationToken)
    {
        var query = BuildScopeQuery(currentQuery, scope);
        var signals = _cache.AggregateAnalysisSignals(load, query, cancellationToken);
        var scopedCount = checked(signals.Sum(signal => signal.Count));
        var totalCount = scope == AnalysisScope.FullLoad
            ? scopedCount
            : _cache.Count(load, cancellationToken: cancellationToken);

        var familyCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        var productCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        var categoryCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        var familyRules = new Dictionary<string, Dictionary<string, AnalysisEventRule>>(
            StringComparer.Ordinal);
        var productRules = new Dictionary<string, Dictionary<string, AnalysisEventRule>>(
            StringComparer.Ordinal);
        var categoryRules = new Dictionary<string, Dictionary<string, AnalysisEventRule>>(
            StringComparer.Ordinal);
        var categoryNames = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var signal in signals)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var product = MatchProduct(signal);
            var matchingRules = AnalysisProfileCatalog.Rules
                .Where(rule => rule.Confidence != AnalysisConfidence.Textual
                    && Matches(rule, signal, product))
                .ToArray();

            foreach (var familyGroup in matchingRules.GroupBy(rule => rule.FamilyId))
            {
                Add(familyCounts, familyGroup.Key, signal.Count);
                AddRules(familyRules, familyGroup.Key, familyGroup);
            }

            foreach (var rule in matchingRules)
            {
                Add(categoryCounts, rule.CategoryId, signal.Count);
                categoryNames.TryAdd(rule.CategoryId, rule.CategoryName);
                AddRule(categoryRules, rule.CategoryId, rule);
            }

            if (product is null)
                continue;

            Add(productCounts, product.Id, signal.Count);
            var productMatches = matchingRules
                .Where(rule => rule.ProductId == product.Id)
                .ToArray();
            if (productMatches.Length > 0)
            {
                AddRules(productRules, product.Id, productMatches);
                continue;
            }

            if (!matchingRules.Any(rule => rule.FamilyId == "antivirus"))
                Add(familyCounts, "antivirus", signal.Count);
            Add(categoryCounts, GeneralCategoryId, signal.Count);
            categoryNames.TryAdd(GeneralCategoryId, GeneralCategoryName);
        }

        AddTextualCounts(
            load,
            query,
            signals,
            familyRules,
            productRules,
            categoryRules,
            categoryCounts,
            categoryNames,
            cancellationToken);

        return new EventAnalysisResult(
            totalCount,
            scopedCount,
            BuildFamilies(familyCounts, familyRules),
            BuildProducts(productCounts, productRules),
            BuildCategories(categoryCounts, categoryNames, categoryRules),
            BuildProviders(signals),
            BuildEventIds(signals),
            BuildHours(signals));
    }

    private void AddTextualCounts(
        CacheLoad load,
        EventQuerySpec query,
        IReadOnlyList<EventAnalysisSignal> signals,
        Dictionary<string, Dictionary<string, AnalysisEventRule>> familyRules,
        Dictionary<string, Dictionary<string, AnalysisEventRule>> productRules,
        Dictionary<string, Dictionary<string, AnalysisEventRule>> categoryRules,
        Dictionary<string, int> categoryCounts,
        Dictionary<string, string> categoryNames,
        CancellationToken cancellationToken)
    {
        foreach (var observed in signals
                     .Select(signal => new { signal.LogName, signal.Provider })
                     .Distinct())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var product = MatchProduct(observed.LogName, observed.Provider);
            if (product is null)
                continue;

            var textualRules = AnalysisProfileCatalog.Rules
                .Where(rule => rule.ProductId == product.Id
                    && rule.Confidence == AnalysisConfidence.Textual)
                .ToArray();
            foreach (var rule in textualRules)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var count = _cache.CountAnalysisTextMatches(
                    load,
                    query,
                    observed.LogName,
                    observed.Provider,
                    rule.MessageTerms,
                    cancellationToken);
                if (count == 0)
                    continue;

                Add(categoryCounts, rule.CategoryId, count);
                categoryNames.TryAdd(rule.CategoryId, rule.CategoryName);
                AddRule(categoryRules, rule.CategoryId, rule);
                AddRule(familyRules, rule.FamilyId, rule);
                AddRule(productRules, product.Id, rule);
            }
        }
    }

    private static EventQuerySpec BuildScopeQuery(
        EventQuerySpec currentQuery,
        AnalysisScope scope) =>
        scope switch
        {
            AnalysisScope.FullLoad => new EventQuerySpec(
                new EventFilter(),
                0,
                Array.Empty<EventMatchClause>(),
                string.Empty),
            AnalysisScope.CurrentFilter => new EventQuerySpec(
                currentQuery.ManualFilter,
                currentQuery.MinOccurrences,
                Array.Empty<EventMatchClause>(),
                string.Empty),
            _ => throw new ArgumentOutOfRangeException(nameof(scope))
        };

    private static bool Matches(
        AnalysisEventRule rule,
        EventAnalysisSignal signal,
        AnalysisProductProfile? product)
    {
        if (!string.IsNullOrWhiteSpace(rule.ChannelName)
            && !string.Equals(
                rule.ChannelName,
                signal.LogName,
                StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (rule.ProviderAliases.Count > 0
            && !rule.ProviderAliases.Any(alias => signal.Provider.Contains(
                alias,
                StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        if (rule.ProductId is not null && rule.ProductId != product?.Id)
            return false;

        return rule.EventIds.Count == 0 || rule.EventIds.Contains(signal.EventId);
    }

    private static AnalysisProductProfile? MatchProduct(EventAnalysisSignal signal) =>
        MatchProduct(signal.LogName, signal.Provider);

    private static AnalysisProductProfile? MatchProduct(string logName, string provider)
    {
        var product = AnalysisProfileCatalog.MatchProduct(provider);
        if (product is not null)
            return product;

        var productId = AnalysisProfileCatalog.Rules
            .Where(rule => rule.ProductId is not null
                && string.Equals(rule.ChannelName, logName, StringComparison.OrdinalIgnoreCase)
                && rule.ProviderAliases.Any(alias => provider.Contains(
                    alias,
                    StringComparison.OrdinalIgnoreCase)))
            .Select(rule => rule.ProductId)
            .Distinct(StringComparer.Ordinal)
            .SingleOrDefault();
        return productId is null
            ? null
            : AnalysisProfileCatalog.Products.Single(candidate => candidate.Id == productId);
    }

    private static IReadOnlyList<AnalysisCount> BuildFamilies(
        IReadOnlyDictionary<string, int> counts,
        IReadOnlyDictionary<string, Dictionary<string, AnalysisEventRule>> positiveRules) =>
        AnalysisProfileCatalog.Families
            .Where(family => counts.GetValueOrDefault(family.Id) > 0)
            .OrderBy(family => family.Order)
            .Select(family => new AnalysisCount(
                family.Id,
                family.DisplayName,
                counts[family.Id],
                BuildSelection(
                    family.Id,
                    family.DisplayName,
                    positiveRules.GetValueOrDefault(family.Id))))
            .ToArray();

    private static IReadOnlyList<AnalysisCount> BuildProducts(
        IReadOnlyDictionary<string, int> counts,
        IReadOnlyDictionary<string, Dictionary<string, AnalysisEventRule>> positiveRules) =>
        AnalysisProfileCatalog.Products
            .Where(product => counts.GetValueOrDefault(product.Id) > 0)
            .Select(product => new AnalysisCount(
                product.Id,
                product.DisplayName,
                counts[product.Id],
                BuildSelection(
                    product.Id,
                    product.DisplayName,
                    positiveRules.GetValueOrDefault(product.Id))))
            .OrderByDescending(item => item.Count)
            .ThenBy(item => item.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToArray();

    private static IReadOnlyList<AnalysisCount> BuildCategories(
        IReadOnlyDictionary<string, int> counts,
        IReadOnlyDictionary<string, string> names,
        IReadOnlyDictionary<string, Dictionary<string, AnalysisEventRule>> positiveRules) =>
        counts
            .Where(pair => pair.Value > 0)
            .Select(pair => new AnalysisCount(
                pair.Key,
                names[pair.Key],
                pair.Value,
                BuildSelection(
                    pair.Key,
                    names[pair.Key],
                    positiveRules.GetValueOrDefault(pair.Key))))
            .OrderByDescending(item => item.Count)
            .ThenBy(item => item.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToArray();

    private static IReadOnlyList<AnalysisCount> BuildProviders(
        IReadOnlyList<EventAnalysisSignal> signals) =>
        signals
            .GroupBy(signal => signal.Provider, StringComparer.OrdinalIgnoreCase)
            .Select(group => new AnalysisCount(
                group.Key,
                group.Key,
                checked(group.Sum(signal => signal.Count)),
                null))
            .OrderByDescending(item => item.Count)
            .ThenBy(item => item.DisplayName, StringComparer.OrdinalIgnoreCase)
            .Take(10)
            .ToArray();

    private static IReadOnlyList<AnalysisCount> BuildEventIds(
        IReadOnlyList<EventAnalysisSignal> signals) =>
        signals
            .GroupBy(signal => signal.EventId)
            .Select(group => new AnalysisCount(
                group.Key.ToString(CultureInfo.InvariantCulture),
                group.Key.ToString(CultureInfo.InvariantCulture),
                checked(group.Sum(signal => signal.Count)),
                null))
            .OrderByDescending(item => item.Count)
            .ThenBy(item => int.Parse(item.Id, CultureInfo.InvariantCulture))
            .Take(15)
            .ToArray();

    private static IReadOnlyList<AnalysisCount> BuildHours(
        IReadOnlyList<EventAnalysisSignal> signals)
    {
        var counts = new int[24];
        foreach (var signal in signals)
        {
            if (signal.Hour is >= 0 and < 24)
                counts[signal.Hour] = checked(counts[signal.Hour] + signal.Count);
        }

        return Enumerable.Range(0, counts.Length)
            .Select(hour => new AnalysisCount(
                hour.ToString(CultureInfo.InvariantCulture),
                $"{hour:00}:00",
                counts[hour],
                null))
            .ToArray();
    }

    private static AnalysisPresetSelection? BuildSelection(
        string id,
        string displayName,
        IReadOnlyDictionary<string, AnalysisEventRule>? positiveRules)
    {
        if (positiveRules is null || positiveRules.Count == 0)
            return null;

        var rules = AnalysisProfileCatalog.Rules
            .Where(rule => positiveRules.ContainsKey(rule.Id))
            .ToArray();
        return new AnalysisPresetSelection(
            id,
            displayName,
            Array.AsReadOnly(rules));
    }

    private static void Add(Dictionary<string, int> counts, string id, int count) =>
        counts[id] = checked(counts.GetValueOrDefault(id) + count);

    private static void AddRules(
        Dictionary<string, Dictionary<string, AnalysisEventRule>> rules,
        string id,
        IEnumerable<AnalysisEventRule> values)
    {
        foreach (var value in values)
            AddRule(rules, id, value);
    }

    private static void AddRule(
        Dictionary<string, Dictionary<string, AnalysisEventRule>> rules,
        string id,
        AnalysisEventRule value)
    {
        if (!rules.TryGetValue(id, out var positive))
        {
            positive = new Dictionary<string, AnalysisEventRule>(StringComparer.Ordinal);
            rules.Add(id, positive);
        }
        positive.TryAdd(value.Id, value);
    }
}

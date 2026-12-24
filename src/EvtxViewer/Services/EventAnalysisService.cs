using System.Globalization;
using EvtxViewer.Core;
using EvtxViewer.Storage;

namespace EvtxViewer.Services;

internal sealed class EventAnalysisService
{
    private const int MaxProviders = 10;
    private const int MaxEventIds = 15;
    private const int HoursPerDay = 24;
    private const char SourceKeySeparator = '\u001F';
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
        var scopedCount = 0;

        var familyCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        var productCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        var categoryCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        var familyRules = new Dictionary<string, Dictionary<string, HashSet<string>>>(
            StringComparer.Ordinal);
        var productRules = new Dictionary<string, Dictionary<string, HashSet<string>>>(
            StringComparer.Ordinal);
        var categoryRules = new Dictionary<string, Dictionary<string, HashSet<string>>>(
            StringComparer.Ordinal);
        var categoryNames = new Dictionary<string, (string FamilyId, string Name)>(StringComparer.Ordinal);
        var familyChannels = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var productChannels = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var productProviders = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        // Canal e provider se repetem em muitos sinais e sao comparados sem diferenciar maiusculas.
        var sources = new Dictionary<string, SourceProfile>(StringComparer.OrdinalIgnoreCase);

        foreach (var signal in signals)
        {
            cancellationToken.ThrowIfCancellationRequested();
            scopedCount = checked(scopedCount + signal.Count);
            var sourceKey = signal.LogName + SourceKeySeparator + signal.Provider;
            if (!sources.TryGetValue(sourceKey, out var source))
            {
                source = ClassifySource(signal.LogName, signal.Provider);
                sources.Add(sourceKey, source);
            }
            var product = source.Product;
            var matchingRules = source.Rules
                .Where(rule => rule.EventIds.Count == 0 || rule.EventIds.Contains(signal.EventId))
                .ToArray();

            foreach (var familyGroup in matchingRules.GroupBy(rule => rule.FamilyId))
            {
                Add(familyCounts, familyGroup.Key, signal.Count);
                AddRules(familyRules, familyGroup.Key, familyGroup, signal.Provider);
                AddChannel(familyChannels, familyGroup.Key, signal.LogName);
            }

            foreach (var rule in matchingRules)
            {
                var categoryKey = CategoryKey(rule.FamilyId, rule.CategoryId);
                Add(categoryCounts, categoryKey, signal.Count);
                categoryNames.TryAdd(categoryKey, (rule.FamilyId, rule.CategoryName));
                AddRule(categoryRules, categoryKey, rule, signal.Provider);
            }

            if (product is null)
                continue;

            Add(productCounts, product.Id, signal.Count);
            AddChannel(productChannels, product.Id, signal.LogName);
            AddChannel(productProviders, product.Id, signal.Provider);
            var productMatches = matchingRules
                .Where(rule => rule.ProductId == product.Id)
                .ToArray();
            if (productMatches.Length > 0)
            {
                AddRules(productRules, product.Id, productMatches, signal.Provider);
                continue;
            }

            if (!matchingRules.Any(rule => rule.FamilyId == AnalysisProfileCatalog.AntivirusFamilyId))
                Add(familyCounts, AnalysisProfileCatalog.AntivirusFamilyId, signal.Count);
            var generalKey = CategoryKey(AnalysisProfileCatalog.AntivirusFamilyId, AnalysisProfileCatalog.GeneralCategoryId);
            Add(categoryCounts, generalKey, signal.Count);
            categoryNames.TryAdd(generalKey, (AnalysisProfileCatalog.AntivirusFamilyId, AnalysisProfileCatalog.GeneralCategoryName));
        }

        AddTextualCounts(
            load,
            query,
            sources.Values,
            familyRules,
            productRules,
            categoryRules,
            categoryCounts,
            categoryNames,
            familyChannels,
            productChannels,
            productProviders,
            cancellationToken);

        var totalCount = scope == AnalysisScope.FullLoad
            ? scopedCount
            : _cache.Count(load, cancellationToken: cancellationToken);
        var families = BuildFamilies(familyCounts, familyRules);
        cancellationToken.ThrowIfCancellationRequested();
        var products = BuildProducts(productCounts, productRules);
        cancellationToken.ThrowIfCancellationRequested();
        var categories = BuildCategories(categoryCounts, categoryNames, categoryRules);
        cancellationToken.ThrowIfCancellationRequested();
        var providers = BuildProviders(signals, cancellationToken);
        var eventIds = BuildEventIds(signals, cancellationToken);
        var hours = BuildHours(signals, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return new EventAnalysisResult(
            totalCount,
            scopedCount,
            families,
            products,
            categories,
            providers,
            eventIds,
            hours,
            BuildChannels(familyChannels),
            BuildChannels(productChannels),
            BuildChannels(productProviders));
    }

    private void AddTextualCounts(
        CacheLoad load,
        EventQuerySpec query,
        IEnumerable<SourceProfile> sources,
        Dictionary<string, Dictionary<string, HashSet<string>>> familyRules,
        Dictionary<string, Dictionary<string, HashSet<string>>> productRules,
        Dictionary<string, Dictionary<string, HashSet<string>>> categoryRules,
        Dictionary<string, int> categoryCounts,
        Dictionary<string, (string FamilyId, string Name)> categoryNames,
        Dictionary<string, HashSet<string>> familyChannels,
        Dictionary<string, HashSet<string>> productChannels,
        Dictionary<string, HashSet<string>> productProviders,
        CancellationToken cancellationToken)
    {
        foreach (var (logName, provider, product, _) in sources)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (product is null || string.IsNullOrWhiteSpace(logName))
                continue;

            foreach (var rule in AnalysisProfileCatalog.Rules.Where(rule =>
                         rule.ProductId == product.Id
                         && rule.Confidence == AnalysisConfidence.Textual))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var count = _cache.CountAnalysisTextMatches(
                    load,
                    query,
                    logName,
                    provider,
                    rule.MessageTerms,
                    cancellationToken);
                if (count == 0)
                    continue;

                var categoryKey = CategoryKey(rule.FamilyId, rule.CategoryId);
                Add(categoryCounts, categoryKey, count);
                categoryNames.TryAdd(categoryKey, (rule.FamilyId, rule.CategoryName));
                AddRule(categoryRules, categoryKey, rule, provider);
                AddRule(familyRules, rule.FamilyId, rule, provider);
                AddRule(productRules, product.Id, rule, provider);
                AddChannel(familyChannels, rule.FamilyId, logName);
                AddChannel(productChannels, product.Id, logName);
                AddChannel(productProviders, product.Id, provider);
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

    private static SourceProfile ClassifySource(string logName, string provider)
    {
        var product = MatchProduct(logName, provider);
        return new SourceProfile(
            logName,
            provider,
            product,
            AnalysisProfileCatalog.Rules
                .Where(rule => rule.Confidence != AnalysisConfidence.Textual
                    && MatchesSource(rule, logName, provider, product))
                .ToArray());
    }

    private static bool MatchesSource(
        AnalysisEventRule rule,
        string logName,
        string provider,
        AnalysisProductProfile? product)
    {
        if (!string.IsNullOrWhiteSpace(rule.ChannelName)
            && !string.Equals(
                rule.ChannelName,
                logName,
                StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (rule.ProviderAliases.Count > 0
            && !rule.ProviderAliases.Any(alias =>
                AnalysisProfileCatalog.MatchesIdentity(provider, alias)))
        {
            return false;
        }

        return rule.ProductId is null || rule.ProductId == product?.Id;
    }

    private static AnalysisProductProfile? MatchProduct(string logName, string provider)
    {
        var product = AnalysisProfileCatalog.MatchProduct(provider);
        if (product is not null)
            return product;

        var productId = AnalysisProfileCatalog.Rules
            .Where(rule => rule.ProductId is not null
                && string.Equals(rule.ChannelName, logName, StringComparison.OrdinalIgnoreCase)
                && rule.ProviderAliases.Any(alias =>
                    AnalysisProfileCatalog.MatchesIdentity(provider, alias)))
            .Select(rule => rule.ProductId)
            .Distinct(StringComparer.Ordinal)
            .SingleOrDefault();
        return productId is null
            ? null
            : AnalysisProfileCatalog.Products.Single(candidate => candidate.Id == productId);
    }

    private static IReadOnlyList<AnalysisCount> BuildFamilies(
        IReadOnlyDictionary<string, int> counts,
        IReadOnlyDictionary<string, Dictionary<string, HashSet<string>>> positiveRules) =>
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
        IReadOnlyDictionary<string, Dictionary<string, HashSet<string>>> positiveRules) =>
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
        IReadOnlyDictionary<string, (string FamilyId, string Name)> names,
        IReadOnlyDictionary<string, Dictionary<string, HashSet<string>>> positiveRules)
    {
        // Nome igual em familias diferentes leva o nome da familia, senao as linhas ficam indistinguiveis.
        var repeatedNames = names.Values
            .GroupBy(category => category.Name, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return counts
            .Where(pair => pair.Value > 0)
            .Select(pair =>
            {
                var (familyId, name) = names[pair.Key];
                var displayName = repeatedNames.Contains(name)
                    ? name + " - " + AnalysisProfileCatalog.Families.Single(family => family.Id == familyId).DisplayName
                    : name;
                return new AnalysisCount(
                    pair.Key,
                    displayName,
                    pair.Value,
                    BuildSelection(
                        pair.Key,
                        displayName,
                        positiveRules.GetValueOrDefault(pair.Key)));
            })
            .OrderByDescending(item => item.Count)
            .ThenBy(item => item.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static IReadOnlyList<AnalysisCount> BuildProviders(
        IReadOnlyList<EventAnalysisSignal> signals,
        CancellationToken cancellationToken)
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var signal in signals)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Add(counts, signal.Provider, signal.Count);
        }

        var ranked = new List<AnalysisCount>(counts.Count);
        foreach (var pair in counts)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ranked.Add(new AnalysisCount(pair.Key, pair.Key, pair.Value, null));
        }
        Sort(
            ranked,
            (left, right) =>
            {
                var byCount = right.Count.CompareTo(left.Count);
                return byCount != 0
                    ? byCount
                    : StringComparer.OrdinalIgnoreCase.Compare(left.DisplayName, right.DisplayName);
            },
            cancellationToken);
        return ranked.Count <= MaxProviders ? ranked : ranked.GetRange(0, MaxProviders);
    }

    private static IReadOnlyList<AnalysisCount> BuildEventIds(
        IReadOnlyList<EventAnalysisSignal> signals,
        CancellationToken cancellationToken)
    {
        var counts = new Dictionary<int, int>();
        foreach (var signal in signals)
        {
            cancellationToken.ThrowIfCancellationRequested();
            counts[signal.EventId] = checked(
                counts.GetValueOrDefault(signal.EventId) + signal.Count);
        }

        var ranked = new List<KeyValuePair<int, int>>(counts.Count);
        foreach (var pair in counts)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ranked.Add(pair);
        }
        Sort(
            ranked,
            (left, right) =>
            {
                var byCount = right.Value.CompareTo(left.Value);
                return byCount != 0 ? byCount : left.Key.CompareTo(right.Key);
            },
            cancellationToken);

        var result = new List<AnalysisCount>(Math.Min(ranked.Count, MaxEventIds));
        for (var index = 0; index < ranked.Count && index < MaxEventIds; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var item = ranked[index];
            var id = item.Key.ToString(CultureInfo.InvariantCulture);
            result.Add(new AnalysisCount(id, id, item.Value, null));
        }
        return result;
    }

    private static IReadOnlyList<AnalysisCount> BuildHours(
        IReadOnlyList<EventAnalysisSignal> signals,
        CancellationToken cancellationToken)
    {
        var counts = new int[HoursPerDay];
        foreach (var signal in signals)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (signal.Hour is >= 0 and < HoursPerDay)
                counts[signal.Hour] = checked(counts[signal.Hour] + signal.Count);
        }

        var result = new List<AnalysisCount>(counts.Length);
        for (var hour = 0; hour < counts.Length; hour++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            result.Add(new AnalysisCount(
                hour.ToString(CultureInfo.InvariantCulture),
                $"{hour:00}:00",
                counts[hour],
                null));
        }
        return result;
    }

    private static AnalysisPresetSelection? BuildSelection(
        string id,
        string displayName,
        IReadOnlyDictionary<string, HashSet<string>>? positiveRules)
    {
        if (positiveRules is null || positiveRules.Count == 0)
            return null;

        // A contagem aceita alias contido no nome; a grade compara o nome inteiro.
        // Por isso a selecao leva tambem os providers que a contagem de fato aceitou.
        var rules = AnalysisProfileCatalog.Rules
            .Where(rule => positiveRules.ContainsKey(rule.Id))
            .Select(rule => rule.ProviderAliases.Count == 0
                ? rule
                : rule with
                {
                    ProviderAliases = Array.AsReadOnly(rule.ProviderAliases
                        .Union(positiveRules[rule.Id], StringComparer.OrdinalIgnoreCase)
                        .ToArray())
                })
            .ToArray();
        return new AnalysisPresetSelection(
            id,
            displayName,
            Array.AsReadOnly(rules));
    }

    /// <summary>O id da categoria so e unico dentro da familia.</summary>
    private static string CategoryKey(string familyId, string categoryId) =>
        familyId + "/" + categoryId;

    private static void Add(Dictionary<string, int> counts, string id, int count) =>
        counts[id] = checked(counts.GetValueOrDefault(id) + count);

    private static void AddChannel(
        Dictionary<string, HashSet<string>> channels,
        string id,
        string channel)
    {
        if (string.IsNullOrWhiteSpace(channel))
            return;

        if (!channels.TryGetValue(id, out var values))
        {
            values = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            channels.Add(id, values);
        }
        values.Add(channel);
    }

    private static IReadOnlyDictionary<string, IReadOnlyList<string>> BuildChannels(
        IReadOnlyDictionary<string, HashSet<string>> channels) => channels.ToDictionary(
            pair => pair.Key,
            pair => (IReadOnlyList<string>)Array.AsReadOnly(pair.Value
                .OrderBy(channel => channel, StringComparer.OrdinalIgnoreCase)
                .ToArray()),
            StringComparer.Ordinal);

    private static void AddRules(
        Dictionary<string, Dictionary<string, HashSet<string>>> rules,
        string id,
        IEnumerable<AnalysisEventRule> values,
        string provider)
    {
        foreach (var value in values)
            AddRule(rules, id, value, provider);
    }

    private static void AddRule(
        Dictionary<string, Dictionary<string, HashSet<string>>> rules,
        string id,
        AnalysisEventRule value,
        string provider)
    {
        if (!rules.TryGetValue(id, out var positive))
        {
            positive = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            rules.Add(id, positive);
        }
        if (!positive.TryGetValue(value.Id, out var providers))
        {
            providers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            positive.Add(value.Id, providers);
        }
        providers.Add(provider);
    }

    private static void Sort<T>(
        List<T> values,
        Comparison<T> comparison,
        CancellationToken cancellationToken)
    {
        try
        {
            values.Sort((left, right) =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                return comparison(left, right);
            });
        }
        catch (InvalidOperationException) when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellationToken);
        }
        cancellationToken.ThrowIfCancellationRequested();
    }

    private sealed record SourceProfile(
        string LogName,
        string Provider,
        AnalysisProductProfile? Product,
        IReadOnlyList<AnalysisEventRule> Rules);
}

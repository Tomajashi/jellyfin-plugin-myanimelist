using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Jellyfin.Data.Enums;
using Jellyfin.Plugin.MyAnimeList.Configuration;
using Jellyfin.Plugin.MyAnimeList.Models;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;

namespace Jellyfin.Plugin.MyAnimeList.Services;

/// <summary>
/// Matches MyAnimeList anime entries against the Jellyfin library using provider IDs and multi-title matching.
/// </summary>
public partial class LibraryMatcherService
{
    private static readonly string[] MalProviderKeys = ["Mal", "MyAnimeList", "MyAnimeListId", "MAL"];

    private readonly ILibraryManager _libraryManager;
    private readonly IUserManager _userManager;
    private readonly Func<PluginConfiguration> _configProvider;

    public LibraryMatcherService(ILibraryManager libraryManager, IUserManager userManager)
        : this(libraryManager, userManager, () => Plugin.Instance?.Configuration ?? new PluginConfiguration())
    {
    }

    public LibraryMatcherService(
        ILibraryManager libraryManager,
        IUserManager userManager,
        Func<PluginConfiguration> configProvider)
    {
        _libraryManager = libraryManager;
        _userManager = userManager;
        _configProvider = configProvider;
    }

    /// <summary>
    /// Queries Jellyfin Series and Movie items accessible to the specified user.
    /// </summary>
    public List<LibraryItemCandidate> GetLibraryCandidates(Guid jellyfinUserId)
    {
        var user = jellyfinUserId != Guid.Empty ? _userManager.GetUserById(jellyfinUserId) : null;
        var query = new InternalItemsQuery(user)
        {
            IncludeItemTypes = [BaseItemKind.Series, BaseItemKind.Movie],
            Recursive = true,
        };

        var items = _libraryManager.GetItemList(query);
        var results = new List<LibraryItemCandidate>(items.Count);

        foreach (var item in items)
        {
            var providerIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (item.ProviderIds != null)
            {
                foreach (var kvp in item.ProviderIds)
                {
                    if (!string.IsNullOrWhiteSpace(kvp.Value))
                    {
                        providerIds[kvp.Key] = kvp.Value.Trim();
                    }
                }
            }

            results.Add(new LibraryItemCandidate
            {
                ItemId = item.Id,
                Name = item.Name ?? string.Empty,
                OriginalTitle = item.OriginalTitle,
                MediaType = item.GetBaseItemKind() == BaseItemKind.Movie ? "Movie" : "Series",
                ProductionYear = item.ProductionYear,
                ProviderIds = providerIds,
            });
        }

        return results;
    }

    /// <summary>
    /// Matches a batch of MAL entries against library candidates.
    /// </summary>
    public Dictionary<int, LibraryMatchResult> MatchEntries(
        IReadOnlyList<MalAnimeListEntry> entries,
        IReadOnlyList<LibraryItemCandidate> libraryItems,
        double? confidenceThresholdOverride = null)
    {
        var threshold = Math.Clamp(
            confidenceThresholdOverride ?? _configProvider().LibraryMatchConfidenceThreshold,
            0.5,
            1.0);

        // Pre-index library items by MAL provider ID and normalized titles for fast O(1) exact lookups.
        var byMalId = new Dictionary<string, LibraryItemCandidate>(StringComparer.OrdinalIgnoreCase);
        var byExactTitle = new Dictionary<string, List<LibraryItemCandidate>>(StringComparer.Ordinal);
        var indexedCandidates = new List<IndexedCandidate>(libraryItems.Count);

        foreach (var item in libraryItems)
        {
            foreach (var key in MalProviderKeys)
            {
                if (item.ProviderIds.TryGetValue(key, out var malIdValue) && !string.IsNullOrWhiteSpace(malIdValue))
                {
                    byMalId.TryAdd(malIdValue.Trim(), item);
                }
            }

            var titles = new HashSet<string>(StringComparer.Ordinal);
            AddNormalizedVariants(titles, item.Name);
            AddNormalizedVariants(titles, item.OriginalTitle);

            foreach (var normalized in titles)
            {
                if (!byExactTitle.TryGetValue(normalized, out var bucket))
                {
                    bucket = [];
                    byExactTitle[normalized] = bucket;
                }

                bucket.Add(item);
            }

            indexedCandidates.Add(new IndexedCandidate(item, titles));
        }

        var results = new Dictionary<int, LibraryMatchResult>(entries.Count);
        foreach (var entry in entries)
        {
            if (entry.Node == null || entry.Node.Id <= 0)
            {
                continue;
            }

            results[entry.Node.Id] = MatchSingle(entry.Node, byMalId, byExactTitle, indexedCandidates, threshold);
        }

        return results;
    }

    private static LibraryMatchResult MatchSingle(
        MalAnimeNode node,
        Dictionary<string, LibraryItemCandidate> byMalId,
        Dictionary<string, List<LibraryItemCandidate>> byExactTitle,
        List<IndexedCandidate> indexedCandidates,
        double threshold)
    {
        // 1. Exact MAL ProviderId match
        if (byMalId.TryGetValue(node.Id.ToString(CultureInfo.InvariantCulture), out var providerMatch))
        {
            return ToMatchResult(providerMatch, "ProviderId", 1.0);
        }

        var malTitles = CollectMalTitles(node);
        var malYear = ExtractMalYear(node);
        var malIsMovie = string.Equals(node.MediaType, "movie", StringComparison.OrdinalIgnoreCase);

        // 2. Exact normalized title match
        LibraryItemCandidate? bestExact = null;
        double bestExactScore = 0;

        foreach (var title in malTitles)
        {
            if (!byExactTitle.TryGetValue(title, out var candidates))
            {
                continue;
            }

            foreach (var candidate in candidates)
            {
                var score = 0.94;
                if (MatchesMediaType(candidate, malIsMovie))
                {
                    score += 0.02;
                }

                if (malYear.HasValue && candidate.ProductionYear.HasValue)
                {
                    var diff = Math.Abs(malYear.Value - candidate.ProductionYear.Value);
                    if (diff == 0)
                    {
                        score += 0.03;
                    }
                    else if (diff == 1)
                    {
                        score += 0.01;
                    }
                    else if (diff > 3)
                    {
                        score -= 0.05;
                    }
                }

                if (score > bestExactScore)
                {
                    bestExactScore = score;
                    bestExact = candidate;
                }
            }
        }

        if (bestExact != null && bestExactScore >= threshold)
        {
            return ToMatchResult(bestExact, "ExactTitle", Math.Min(0.99, Math.Round(bestExactScore, 3)));
        }

        // 3. Fuzzy similarity match across candidate titles
        LibraryItemCandidate? bestFuzzy = null;
        double bestFuzzyScore = 0;

        foreach (var candidate in indexedCandidates)
        {
            if (candidate.NormalizedTitles.Count == 0)
            {
                continue;
            }

            double maxTitleSim = 0;
            foreach (var malTitle in malTitles)
            {
                if (malTitle.Length < 3)
                {
                    continue;
                }

                foreach (var libTitle in candidate.NormalizedTitles)
                {
                    if (libTitle.Length < 3)
                    {
                        continue;
                    }

                    // Quick length ratio guard to skip obvious mismatches fast
                    var minLen = Math.Min(malTitle.Length, libTitle.Length);
                    var maxLen = Math.Max(malTitle.Length, libTitle.Length);
                    if ((double)minLen / maxLen < 0.65)
                    {
                        continue;
                    }

                    var sim = ComputeSimilarity(malTitle, libTitle);
                    if (sim > maxTitleSim)
                    {
                        maxTitleSim = sim;
                    }
                }
            }

            if (maxTitleSim < threshold - 0.05)
            {
                continue;
            }

            var adjusted = maxTitleSim;
            if (!MatchesMediaType(candidate.Item, malIsMovie))
            {
                adjusted -= 0.04;
            }

            if (malYear.HasValue && candidate.Item.ProductionYear.HasValue)
            {
                var diff = Math.Abs(malYear.Value - candidate.Item.ProductionYear.Value);
                if (diff == 0)
                {
                    adjusted += 0.03;
                }
                else if (diff > 3)
                {
                    adjusted -= 0.08;
                }
            }

            if (adjusted > bestFuzzyScore)
            {
                bestFuzzyScore = adjusted;
                bestFuzzy = candidate.Item;
            }
        }

        if (bestFuzzy != null && bestFuzzyScore >= threshold)
        {
            return ToMatchResult(bestFuzzy, "FuzzyTitle", Math.Min(0.95, Math.Round(bestFuzzyScore, 3)));
        }

        return new LibraryMatchResult { IsInLibrary = false, MatchMethod = "None", Confidence = 0 };
    }

    private static LibraryMatchResult ToMatchResult(LibraryItemCandidate item, string method, double confidence)
    {
        item.ProviderIds.TryGetValue("Tmdb", out var tmdbId);
        item.ProviderIds.TryGetValue("Imdb", out var imdbId);
        if (!item.ProviderIds.TryGetValue("AniDb", out var aniDbId))
        {
            item.ProviderIds.TryGetValue("Anidb", out aniDbId);
        }

        return new LibraryMatchResult
        {
            IsInLibrary = true,
            JellyfinItemId = item.ItemId,
            JellyfinTitle = item.Name,
            JellyfinMediaType = item.MediaType,
            ProductionYear = item.ProductionYear,
            MatchMethod = method,
            Confidence = confidence,
            TmdbId = tmdbId,
            ImdbId = imdbId,
            AniDbId = aniDbId,
        };
    }

    private static bool MatchesMediaType(LibraryItemCandidate candidate, bool malIsMovie)
    {
        var candidateIsMovie = string.Equals(candidate.MediaType, "Movie", StringComparison.OrdinalIgnoreCase);
        return candidateIsMovie == malIsMovie;
    }

    public static int? ExtractMalYear(MalAnimeNode node)
    {
        if (node.StartSeason?.Year is > 1900)
        {
            return node.StartSeason.Year;
        }

        if (!string.IsNullOrWhiteSpace(node.StartDate)
            && node.StartDate.Length >= 4
            && int.TryParse(node.StartDate[..4], NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedYear))
        {
            return parsedYear;
        }

        return null;
    }

    private static HashSet<string> CollectMalTitles(MalAnimeNode node)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        AddNormalizedVariants(set, node.Title);
        if (node.AlternativeTitles != null)
        {
            AddNormalizedVariants(set, node.AlternativeTitles.En);
            AddNormalizedVariants(set, node.AlternativeTitles.Ja);
            if (node.AlternativeTitles.Synonyms != null)
            {
                foreach (var syn in node.AlternativeTitles.Synonyms)
                {
                    AddNormalizedVariants(set, syn);
                }
            }
        }

        return set;
    }

    private static void AddNormalizedVariants(HashSet<string> target, string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return;
        }

        var normalized = NormalizeTitle(raw);
        if (!string.IsNullOrEmpty(normalized))
        {
            target.Add(normalized);
        }

        // Also add season-stripped variant so "Attack on Titan Season 2" can match series "Attack on Titan"
        var stripped = SeasonSuffixRegex().Replace(raw, string.Empty).Trim();
        if (!string.Equals(stripped, raw, StringComparison.Ordinal))
        {
            var normalizedStripped = NormalizeTitle(stripped);
            if (normalizedStripped.Length >= 3)
            {
                target.Add(normalizedStripped);
            }
        }
    }

    public static string NormalizeTitle(string input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return string.Empty;
        }

        var decomposed = input.Normalize(NormalizationForm.FormKD);
        var sb = new StringBuilder(decomposed.Length);
        var lastWasSpace = true;

        foreach (var ch in decomposed)
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (category == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            if (char.IsLetterOrDigit(ch))
            {
                sb.Append(char.ToLowerInvariant(ch));
                lastWasSpace = false;
            }
            else if (!lastWasSpace)
            {
                sb.Append(' ');
                lastWasSpace = true;
            }
        }

        return sb.ToString().Trim();
    }

    public static double ComputeSimilarity(string a, string b)
    {
        if (string.Equals(a, b, StringComparison.Ordinal))
        {
            return 1.0;
        }

        if (a.Length == 0 || b.Length == 0)
        {
            return 0.0;
        }

        var distance = LevenshteinDistance(a, b);
        var maxLen = Math.Max(a.Length, b.Length);
        return 1.0 - ((double)distance / maxLen);
    }

    private static int LevenshteinDistance(string s, string t)
    {
        var n = s.Length;
        var m = t.Length;
        var prev = new int[m + 1];
        var curr = new int[m + 1];

        for (var j = 0; j <= m; j++)
        {
            prev[j] = j;
        }

        for (var i = 1; i <= n; i++)
        {
            curr[0] = i;
            for (var j = 1; j <= m; j++)
            {
                var cost = s[i - 1] == t[j - 1] ? 0 : 1;
                curr[j] = Math.Min(
                    Math.Min(curr[j - 1] + 1, prev[j] + 1),
                    prev[j - 1] + cost);
            }

            (prev, curr) = (curr, prev);
        }

        return prev[m];
    }

    [GeneratedRegex(@"\s*(?:season\s*\d+|\d+(?:st|nd|rd|th)\s*season|part\s*\d+|cour\s*\d+|\(\d{4}\))\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex SeasonSuffixRegex();

    private sealed record IndexedCandidate(LibraryItemCandidate Item, HashSet<string> NormalizedTitles);
}

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Jellyfin.Data.Enums;
using Jellyfin.Plugin.MyAnimeList.Configuration;
using Jellyfin.Plugin.MyAnimeList.Data;
using Jellyfin.Plugin.MyAnimeList.Models;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;

namespace Jellyfin.Plugin.MyAnimeList.Services;

/// <summary>
/// Matches MyAnimeList anime entries against the Jellyfin library using provider IDs,
/// Jellyfin season metadata, iterative anime season/part/arc normalization, and fuzzy title matching.
/// </summary>
public partial class LibraryMatcherService
{
    private static readonly string[] MalProviderKeys = ["Mal", "MyAnimeList", "MyAnimeListId", "MAL"];

    private static readonly Dictionary<string, int> RomanNumerals = new(StringComparer.OrdinalIgnoreCase)
    {
        ["II"] = 2,
        ["III"] = 3,
        ["IV"] = 4,
        ["V"] = 5,
        ["VI"] = 6,
        ["VII"] = 7,
        ["VIII"] = 8,
        ["IX"] = 9,
        ["X"] = 10,
    };

    private readonly ILibraryManager _libraryManager;
    private readonly IUserManager _userManager;
    private readonly IUserDataManager? _userDataManager;
    private readonly ManualMatchRepository? _manualMatchRepository;
    private readonly Func<PluginConfiguration> _configProvider;

    public LibraryMatcherService(
        ILibraryManager libraryManager,
        IUserManager userManager,
        IUserDataManager userDataManager,
        ManualMatchRepository manualMatchRepository)
        : this(libraryManager, userManager, userDataManager, manualMatchRepository, () => Plugin.Instance?.Configuration ?? new PluginConfiguration())
    {
    }

    public LibraryMatcherService(
        ILibraryManager libraryManager,
        IUserManager userManager,
        Func<PluginConfiguration> configProvider,
        ManualMatchRepository? manualMatchRepository = null)
        : this(libraryManager, userManager, null, manualMatchRepository, configProvider)
    {
    }

    public LibraryMatcherService(
        ILibraryManager libraryManager,
        IUserManager userManager,
        IUserDataManager? userDataManager,
        ManualMatchRepository? manualMatchRepository,
        Func<PluginConfiguration> configProvider)
    {
        _libraryManager = libraryManager;
        _userManager = userManager;
        _userDataManager = userDataManager;
        _manualMatchRepository = manualMatchRepository;
        _configProvider = configProvider;
    }

    /// <summary>
    /// Lists top-level Jellyfin library folders accessible to the specified user.
    /// </summary>
    public List<JellyfinLibraryFolderDto> GetUserLibraries(Guid jellyfinUserId)
    {
        var user = jellyfinUserId != Guid.Empty ? _userManager.GetUserById(jellyfinUserId) : null;
        var root = _libraryManager.GetUserRootFolder();
        var children = user != null ? root.GetChildren(user, true) : root.Children;

        var results = new List<JellyfinLibraryFolderDto>();
        foreach (var child in children)
        {
            var collectionType = (child as CollectionFolder)?.CollectionType?.ToString();
            // Skip music/books/playlists libraries that cannot hold anime series/movies.
            if (string.Equals(collectionType, "music", StringComparison.OrdinalIgnoreCase)
                || string.Equals(collectionType, "books", StringComparison.OrdinalIgnoreCase)
                || string.Equals(collectionType, "playlists", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var name = child.Name ?? string.Empty;
            results.Add(new JellyfinLibraryFolderDto
            {
                Id = child.Id,
                Name = name,
                CollectionType = collectionType,
                LooksLikeAnime = name.Contains("anime", StringComparison.OrdinalIgnoreCase),
            });
        }

        return results.OrderByDescending(l => l.LooksLikeAnime).ThenBy(l => l.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// Queries Jellyfin Series, Season, and Movie items accessible to the specified user, optionally scoped to a single library.
    /// </summary>
    public List<LibraryItemCandidate> GetLibraryCandidates(Guid jellyfinUserId, Guid? libraryId = null)
    {
        var user = jellyfinUserId != Guid.Empty ? _userManager.GetUserById(jellyfinUserId) : null;
        var itemQuery = new InternalItemsQuery(user)
        {
            IncludeItemTypes = [BaseItemKind.Series, BaseItemKind.Movie],
            Recursive = true,
        };

        if (libraryId.HasValue && libraryId.Value != Guid.Empty)
        {
            itemQuery.AncestorIds = [libraryId.Value];
        }

        var items = _libraryManager.GetItemList(itemQuery);

        // Also pull Season children so multi-season anime (e.g. "Entertainment District Arc", Seasons 1-4)
        // can be matched by season name and report season counts cleanly.
        var seasonsBySeriesId = new Dictionary<Guid, (List<int> Numbers, List<string> Names)>();
        var seasonQuery = new InternalItemsQuery(user)
        {
            IncludeItemTypes = [BaseItemKind.Season],
            Recursive = true,
        };

        if (libraryId.HasValue && libraryId.Value != Guid.Empty)
        {
            seasonQuery.AncestorIds = [libraryId.Value];
        }

        var seasons = _libraryManager.GetItemList(seasonQuery);

        foreach (var seasonItem in seasons)
        {
            if (seasonItem is not Season season || season.SeriesId == Guid.Empty)
            {
                continue;
            }

            if (!seasonsBySeriesId.TryGetValue(season.SeriesId, out var bucket))
            {
                bucket = ([], []);
                seasonsBySeriesId[season.SeriesId] = bucket;
            }

            if (season.IndexNumber.HasValue && season.IndexNumber.Value > 0 && !bucket.Numbers.Contains(season.IndexNumber.Value))
            {
                bucket.Numbers.Add(season.IndexNumber.Value);
            }

            if (!string.IsNullOrWhiteSpace(season.Name)
                && !GenericSeasonNameRegex().IsMatch(season.Name.Trim()))
            {
                bucket.Names.Add(season.Name.Trim());
            }
        }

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

            var userData = user != null && _userDataManager != null
                ? _userDataManager.GetUserData(user, item)
                : null;

            var candidate = new LibraryItemCandidate
            {
                ItemId = item.Id,
                Name = item.Name ?? string.Empty,
                OriginalTitle = item.OriginalTitle,
                MediaType = item.GetBaseItemKind() == BaseItemKind.Movie ? "Movie" : "Series",
                ProductionYear = item.ProductionYear,
                Genres = item.Genres?.Where(g => !string.IsNullOrWhiteSpace(g)).ToList() ?? [],
                IsPlayed = userData?.Played ?? false,
                NativeUserRating = userData?.Rating,
                ProviderIds = providerIds,
            };

            if (seasonsBySeriesId.TryGetValue(item.Id, out var seasonInfo))
            {
                seasonInfo.Numbers.Sort();
                candidate.SeasonNumbers = seasonInfo.Numbers;
                candidate.SeasonNames = seasonInfo.Names;
            }

            results.Add(candidate);
        }

        return results;
    }

    /// <summary>
    /// Searches the user's Jellyfin Series and Movie items for manual MAL linking.
    /// </summary>
    public List<LibrarySearchItemDto> SearchLibraryCandidates(Guid jellyfinUserId, string? query, int limit = 25)
    {
        var candidates = GetLibraryCandidates(jellyfinUserId);
        var clampedLimit = Math.Clamp(limit, 1, 100);
        var term = query?.Trim() ?? string.Empty;
        var normTerm = NormalizeTitle(term);

        IEnumerable<LibraryItemCandidate> filtered;
        if (string.IsNullOrEmpty(term))
        {
            filtered = candidates.OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase);
        }
        else
        {
            filtered = candidates
                .Select(c =>
                {
                    var exactContains = c.Name.Contains(term, StringComparison.OrdinalIgnoreCase)
                        || (c.OriginalTitle?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false);
                    var normName = NormalizeTitle(c.Name);
                    var normOrig = NormalizeTitle(c.OriginalTitle ?? string.Empty);
                    var normContains = !string.IsNullOrEmpty(normTerm)
                        && (normName.Contains(normTerm, StringComparison.Ordinal)
                            || normOrig.Contains(normTerm, StringComparison.Ordinal));
                    var sim = Math.Max(
                        ComputeSimilarity(normTerm, normName),
                        string.IsNullOrEmpty(normOrig) ? 0 : ComputeSimilarity(normTerm, normOrig));

                    var rank = exactContains ? 2.0 + sim : (normContains ? 1.5 + sim : sim);
                    return (Candidate: c, Rank: rank, Included: exactContains || normContains || sim >= 0.45);
                })
                .Where(x => x.Included)
                .OrderByDescending(x => x.Rank)
                .ThenBy(x => x.Candidate.Name, StringComparer.OrdinalIgnoreCase)
                .Select(x => x.Candidate);
        }

        return filtered
            .Take(clampedLimit)
            .Select(c => new LibrarySearchItemDto
            {
                ItemId = c.ItemId,
                Name = c.Name,
                OriginalTitle = c.OriginalTitle,
                MediaType = c.MediaType,
                ProductionYear = c.ProductionYear,
                SeasonCount = c.SeasonNumbers.Count > 0 ? c.SeasonNumbers.Count : null,
            })
            .ToList();
    }

    /// <summary>
    /// Matches a batch of MAL entries against library candidates.
    /// </summary>
    public Dictionary<int, LibraryMatchResult> MatchEntries(
        IReadOnlyList<MalAnimeListEntry> entries,
        IReadOnlyList<LibraryItemCandidate> libraryItems,
        double? confidenceThresholdOverride = null,
        IReadOnlyDictionary<int, Guid>? manualMatchesOverride = null)
    {
        var threshold = Math.Clamp(
            confidenceThresholdOverride ?? _configProvider().LibraryMatchConfidenceThreshold,
            0.5,
            1.0);

        var manualMap = manualMatchesOverride ?? _manualMatchRepository?.GetMap();
        var byItemId = libraryItems.ToDictionary(i => i.ItemId);

        var byMalId = new Dictionary<string, LibraryItemCandidate>(StringComparer.OrdinalIgnoreCase);
        var byExactTitle = new Dictionary<string, List<LibraryItemCandidate>>(StringComparer.Ordinal);
        var bySeriesBaseTitle = new Dictionary<string, List<LibraryItemCandidate>>(StringComparer.Ordinal);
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
            AddTitleVariants(titles, item.Name);
            AddTitleVariants(titles, item.OriginalTitle);

            foreach (var normalized in titles)
            {
                AddToIndex(byExactTitle, normalized, item);
            }

            // For Series, also index franchise base titles (segments around ':' and ' - ') so
            // multi-season / arc MAL entries (e.g. "Kimetsu no Yaiba: Yuukaku-hen",
            // "Sword Art Online: Alicization", "Kaguya-sama: Love is War -Ultra Romantic-") match gracefully.
            var baseTitles = new HashSet<string>(StringComparer.Ordinal);
            var normalizedSeasonNames = new HashSet<string>(StringComparer.Ordinal);
            if (!string.Equals(item.MediaType, "Movie", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var t in titles)
                {
                    baseTitles.Add(t);
                }

                AddColonAndDashSegments(baseTitles, item.Name);
                AddColonAndDashSegments(baseTitles, item.OriginalTitle);

                foreach (var b in baseTitles)
                {
                    AddToIndex(bySeriesBaseTitle, b, item);
                }

                foreach (var sn in item.SeasonNames)
                {
                    var normSn = NormalizeTitle(sn);
                    if (normSn.Length >= 4)
                    {
                        normalizedSeasonNames.Add(normSn);
                    }
                }
            }

            indexedCandidates.Add(new IndexedCandidate(item, titles, baseTitles, normalizedSeasonNames));
        }

        var results = new Dictionary<int, LibraryMatchResult>(entries.Count);
        foreach (var entry in entries)
        {
            if (entry.Node == null || entry.Node.Id <= 0)
            {
                continue;
            }

            // Priority 0: Explicit manual MAL ID -> Jellyfin item override
            if (manualMap != null
                && manualMap.TryGetValue(entry.Node.Id, out var manualItemId)
                && byItemId.TryGetValue(manualItemId, out var manualItem))
            {
                var manualResult = ToMatchResult(manualItem, "ManualMatch", 1.0, ExtractSeasonNumber(entry.Node));
                manualResult.IsManualMatch = true;
                results[entry.Node.Id] = manualResult;
                continue;
            }

            results[entry.Node.Id] = MatchSingle(entry.Node, byMalId, byExactTitle, bySeriesBaseTitle, indexedCandidates, threshold);
        }

        return results;
    }

    /// <summary>
    /// Returns all Jellyfin library items that were NOT matched to any entry in the user's MAL list.
    /// </summary>
    public List<LibraryItemCandidate> FindLibraryItemsNotInMal(
        IReadOnlyList<MalAnimeListEntry> malEntries,
        IReadOnlyList<LibraryItemCandidate> libraryItems,
        double? confidenceThresholdOverride = null)
    {
        var matches = MatchEntries(malEntries, libraryItems, confidenceThresholdOverride);
        var matchedItemIds = matches.Values
            .Where(m => m.IsInLibrary && m.JellyfinItemId.HasValue)
            .Select(m => m.JellyfinItemId!.Value)
            .ToHashSet();

        return libraryItems
            .Where(item => !matchedItemIds.Contains(item.ItemId))
            .OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static int? ExtractProviderMalId(LibraryItemCandidate candidate)
    {
        foreach (var key in MalProviderKeys)
        {
            if (candidate.ProviderIds.TryGetValue(key, out var raw)
                && int.TryParse(raw?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
                && parsed > 0)
            {
                return parsed;
            }
        }

        return null;
    }

    private static LibraryMatchResult MatchSingle(
        MalAnimeNode node,
        Dictionary<string, LibraryItemCandidate> byMalId,
        Dictionary<string, List<LibraryItemCandidate>> byExactTitle,
        Dictionary<string, List<LibraryItemCandidate>> bySeriesBaseTitle,
        List<IndexedCandidate> indexedCandidates,
        double threshold)
    {
        var malSeasonNum = ExtractSeasonNumber(node);

        // 1. Exact MAL ProviderId match
        if (byMalId.TryGetValue(node.Id.ToString(CultureInfo.InvariantCulture), out var providerMatch))
        {
            return ToMatchResult(providerMatch, "ProviderId", 1.0, malSeasonNum);
        }

        var malTitles = CollectMalTitles(node);
        var malBaseTitles = CollectMalFranchiseBases(node);
        var malSubtitles = CollectMalSubtitles(node);
        var malYear = ExtractMalYear(node);
        var malIsMovie = string.Equals(node.MediaType, "movie", StringComparison.OrdinalIgnoreCase);

        // 2. Exact normalized or season-stripped title match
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

                score += ComputeYearAdjustment(malYear, candidate, malIsMovie, isExact: true);

                if (score > bestExactScore)
                {
                    bestExactScore = score;
                    bestExact = candidate;
                }
            }
        }

        if (bestExact != null && bestExactScore >= threshold)
        {
            var method = malSeasonNum.HasValue && !malIsMovie ? "SeasonMatch" : "ExactTitle";
            return ToMatchResult(bestExact, method, Math.Min(0.99, Math.Round(bestExactScore, 3)), malSeasonNum);
        }

        // 3. Multi-season / Arc / Franchise base match for non-movie MAL entries against Jellyfin Series
        if (!malIsMovie)
        {
            LibraryItemCandidate? bestSeriesMatch = null;
            string bestSeriesMethod = "SeasonMatch";
            double bestSeriesScore = 0;

            foreach (var baseTitle in malBaseTitles)
            {
                if (!bySeriesBaseTitle.TryGetValue(baseTitle, out var candidates))
                {
                    continue;
                }

                foreach (var candidate in candidates)
                {
                    var score = 0.91;
                    var method = "SeasonMatch";

                    // Bonus if MAL arc subtitle also matches one of Jellyfin's named Seasons
                    if (candidate.SeasonNames.Count > 0 && malSubtitles.Count > 0)
                    {
                        var normSeasons = candidate.SeasonNames.Select(NormalizeTitle).Where(s => s.Length >= 4).ToList();
                        if (malSubtitles.Any(sub => normSeasons.Any(ns => ns == sub || ns.Contains(sub, StringComparison.Ordinal) || sub.Contains(ns, StringComparison.Ordinal))))
                        {
                            score = 0.96;
                            method = "SeasonNameMatch";
                        }
                    }

                    score += ComputeYearAdjustment(malYear, candidate, malIsMovie: false, isExact: false);

                    if (score > bestSeriesScore)
                    {
                        bestSeriesScore = score;
                        bestSeriesMatch = candidate;
                        bestSeriesMethod = method;
                    }
                }
            }

            if (bestSeriesMatch != null && bestSeriesScore >= threshold)
            {
                return ToMatchResult(bestSeriesMatch, bestSeriesMethod, Math.Min(0.97, Math.Round(bestSeriesScore, 3)), malSeasonNum);
            }
        }

        // 4. Fuzzy similarity match across candidate titles (and franchise bases for non-movies)
        LibraryItemCandidate? bestFuzzy = null;
        double bestFuzzyScore = 0;

        foreach (var candidate in indexedCandidates)
        {
            var libTitleSet = !malIsMovie && candidate.BaseTitles.Count > 0
                ? candidate.BaseTitles
                : candidate.NormalizedTitles;

            if (libTitleSet.Count == 0)
            {
                continue;
            }

            var malTitleSet = !malIsMovie ? malBaseTitles : malTitles;

            double maxTitleSim = 0;
            foreach (var malTitle in malTitleSet)
            {
                if (malTitle.Length < 4)
                {
                    continue;
                }

                foreach (var libTitle in libTitleSet)
                {
                    if (libTitle.Length < 4)
                    {
                        continue;
                    }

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
                adjusted -= 0.06;
            }

            adjusted += ComputeYearAdjustment(malYear, candidate.Item, malIsMovie, isExact: false);

            if (adjusted > bestFuzzyScore)
            {
                bestFuzzyScore = adjusted;
                bestFuzzy = candidate.Item;
            }
        }

        if (bestFuzzy != null && bestFuzzyScore >= threshold)
        {
            return ToMatchResult(bestFuzzy, "FuzzyTitle", Math.Min(0.95, Math.Round(bestFuzzyScore, 3)), malSeasonNum);
        }

        return new LibraryMatchResult { IsInLibrary = false, MatchMethod = "None", Confidence = 0 };
    }

    private static double ComputeYearAdjustment(int? malYear, LibraryItemCandidate candidate, bool malIsMovie, bool isExact)
    {
        if (!malYear.HasValue || !candidate.ProductionYear.HasValue)
        {
            return 0;
        }

        var diff = malYear.Value - candidate.ProductionYear.Value;

        if (diff == 0)
        {
            return 0.03;
        }

        if (Math.Abs(diff) == 1)
        {
            return 0.01;
        }

        // For TV Series, subsequent seasons ALWAYS air years AFTER Season 1's ProductionYear in Jellyfin
        // (e.g. Attack on Titan 2013 -> Final Season 2023, Bleach 2004 -> TYBW 2022). Never penalize later years!
        var candidateIsSeries = !string.Equals(candidate.MediaType, "Movie", StringComparison.OrdinalIgnoreCase);
        if (!malIsMovie && candidateIsSeries)
        {
            // Only mildly penalize if MAL entry aired significantly BEFORE the Jellyfin series even began.
            return diff < -2 ? -0.06 : 0;
        }

        // For movies, large year gap usually means remake/different film.
        if (Math.Abs(diff) > 3)
        {
            return isExact ? -0.05 : -0.08;
        }

        return 0;
    }

    private static LibraryMatchResult ToMatchResult(
        LibraryItemCandidate item,
        string method,
        double confidence,
        int? matchedSeasonNumber)
    {
        item.ProviderIds.TryGetValue("Tmdb", out var tmdbId);
        item.ProviderIds.TryGetValue("Imdb", out var imdbId);
        if (!item.ProviderIds.TryGetValue("AniDb", out var aniDbId))
        {
            item.ProviderIds.TryGetValue("Anidb", out aniDbId);
        }

        var seasonCount = item.SeasonNumbers.Count > 0 ? item.SeasonNumbers.Count : (int?)null;
        var detail = seasonCount.HasValue
            ? $"Matched to \"{item.Name}\" ({seasonCount} {(seasonCount == 1 ? "season" : "seasons")} in Jellyfin) via {method}"
            : $"Matched to \"{item.Name}\" via {method}";

        return new LibraryMatchResult
        {
            IsInLibrary = true,
            JellyfinItemId = item.ItemId,
            JellyfinTitle = item.Name,
            JellyfinMediaType = item.MediaType,
            ProductionYear = item.ProductionYear,
            MatchMethod = method,
            Confidence = confidence,
            MatchedSeasonNumber = matchedSeasonNumber,
            LibrarySeasonCount = seasonCount,
            MatchDetail = detail,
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

    /// <summary>
    /// Extracts an explicit season number from a MAL anime's titles (e.g. "Season 3", "2nd Season", "Overlord IV", "My Hero Academia 5").
    /// </summary>
    public static int? ExtractSeasonNumber(MalAnimeNode node)
    {
        var titles = new List<string?> { node.AlternativeTitles?.En, node.Title };
        if (node.AlternativeTitles?.Synonyms != null)
        {
            titles.AddRange(node.AlternativeTitles.Synonyms);
        }

        foreach (var raw in titles)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            var seasonMatch = ExplicitSeasonNumberRegex().Match(raw);
            if (seasonMatch.Success)
            {
                var numStr = seasonMatch.Groups["n1"].Success ? seasonMatch.Groups["n1"].Value
                    : seasonMatch.Groups["n2"].Success ? seasonMatch.Groups["n2"].Value
                    : seasonMatch.Groups["n3"].Value;
                if (int.TryParse(numStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n is >= 2 and <= 30)
                {
                    return n;
                }
            }

            var romanMatch = RomanSeasonRegex().Match(raw);
            if (romanMatch.Success && RomanNumerals.TryGetValue(romanMatch.Groups["r"].Value, out var romanVal))
            {
                return romanVal;
            }

            var trailingDigitMatch = TrailingSeasonDigitRegex().Match(raw);
            if (trailingDigitMatch.Success
                && int.TryParse(trailingDigitMatch.Groups["d"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var digit)
                && digit is >= 2 and <= 20)
            {
                return digit;
            }
        }

        return null;
    }

    /// <summary>
    /// Iteratively strips stacked anime season/cour/part/roman-numeral/final-season markers
    /// (e.g. "Attack on Titan Season 3 Part 2" -> "Attack on Titan", "Mushoku Tensei II: ... Part 2" -> "Mushoku Tensei: ...").
    /// </summary>
    public static string StripSeasonAndPartSuffixes(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var current = raw.Trim();

        // Normalize Roman numerals immediately before a colon (e.g. "Mushoku Tensei II: Jobless..." -> "Mushoku Tensei: Jobless...")
        current = RomanBeforeColonRegex().Replace(current, ":");

        // Iteratively strip trailing season/part/cour/roman/digit markers up to 5 passes
        for (var pass = 0; pass < 5; pass++)
        {
            var next = TrailingSeasonPartRegex().Replace(current, string.Empty).Trim();
            next = TrailingSeparatorRegex().Replace(next, string.Empty).Trim();

            if (string.Equals(next, current, StringComparison.Ordinal))
            {
                next = TrailingRomanNumeralRegex().Replace(current, string.Empty).Trim();
                next = TrailingSeparatorRegex().Replace(next, string.Empty).Trim();
            }

            if (string.Equals(next, current, StringComparison.Ordinal))
            {
                next = TrailingSeasonDigitRegex().Replace(current, string.Empty).Trim();
                next = TrailingSeparatorRegex().Replace(next, string.Empty).Trim();
            }

            if (string.Equals(next, current, StringComparison.Ordinal) || next.Length < 3)
            {
                break;
            }

            current = next;
        }

        return current;
    }

    private static HashSet<string> CollectMalTitles(MalAnimeNode node)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        AddTitleVariants(set, node.Title);
        if (node.AlternativeTitles != null)
        {
            AddTitleVariants(set, node.AlternativeTitles.En);
            AddTitleVariants(set, node.AlternativeTitles.Ja);
            if (node.AlternativeTitles.Synonyms != null)
            {
                foreach (var syn in node.AlternativeTitles.Synonyms)
                {
                    AddTitleVariants(set, syn);
                }
            }
        }

        return set;
    }

    private static HashSet<string> CollectMalFranchiseBases(MalAnimeNode node)
    {
        var set = CollectMalTitles(node);
        AddColonPrefix(set, node.Title);
        if (node.AlternativeTitles != null)
        {
            AddColonPrefix(set, node.AlternativeTitles.En);
            AddColonPrefix(set, node.AlternativeTitles.Ja);
            if (node.AlternativeTitles.Synonyms != null)
            {
                foreach (var syn in node.AlternativeTitles.Synonyms)
                {
                    AddColonPrefix(set, syn);
                }
            }
        }

        return set;
    }

    private static HashSet<string> CollectMalSubtitles(MalAnimeNode node)
    {
        var subs = new HashSet<string>(StringComparer.Ordinal);
        ExtractSubtitle(subs, node.Title);
        ExtractSubtitle(subs, node.AlternativeTitles?.En);
        return subs;
    }

    private static void ExtractSubtitle(HashSet<string> target, string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return;
        }

        var colonIdx = raw.IndexOf(':');
        if (colonIdx > 0 && colonIdx < raw.Length - 1)
        {
            var after = StripSeasonAndPartSuffixes(raw[(colonIdx + 1)..]);
            var norm = NormalizeTitle(after);
            if (norm.Length >= 4)
            {
                target.Add(norm);
            }
        }
    }

    private static void AddTitleVariants(HashSet<string> target, string? raw)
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

        var stripped = StripSeasonAndPartSuffixes(raw);
        if (!string.Equals(stripped, raw, StringComparison.Ordinal))
        {
            var normalizedStripped = NormalizeTitle(stripped);
            if (normalizedStripped.Length >= 3)
            {
                target.Add(normalizedStripped);
            }
        }
    }

    private static void AddColonPrefix(HashSet<string> target, string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return;
        }

        // Prefix before ":" (e.g. "Kimetsu no Yaiba: Yuukaku-hen" -> "Kimetsu no Yaiba")
        var colonIdx = raw.IndexOf(':');
        if (colonIdx > 0)
        {
            var prefix = StripSeasonAndPartSuffixes(raw[..colonIdx]);
            var norm = NormalizeTitle(prefix);
            if (norm.Length >= 5)
            {
                target.Add(norm);
            }
        }

        // Prefix before " - " or " -" (e.g. "Kaguya-sama: Love is War -Ultra Romantic-" -> "Kaguya-sama: Love is War")
        var dashMatch = SubtitleDashSplitRegex().Match(raw);
        if (dashMatch.Success && dashMatch.Index > 0)
        {
            var prefix = StripSeasonAndPartSuffixes(raw[..dashMatch.Index]);
            var norm = NormalizeTitle(prefix);
            if (norm.Length >= 5)
            {
                target.Add(norm);
            }
        }
    }

    private static void AddColonAndDashSegments(HashSet<string> target, string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return;
        }

        AddColonPrefix(target, raw);

        // Also index the right-hand side of "English: Romaji" Jellyfin Series titles
        // (e.g. "Demon Slayer: Kimetsu no Yaiba" -> also indexes "kimetsu no yaiba")
        var colonIdx = raw.IndexOf(':');
        if (colonIdx > 0 && colonIdx < raw.Length - 1)
        {
            var right = StripSeasonAndPartSuffixes(raw[(colonIdx + 1)..]);
            var normRight = NormalizeTitle(right);
            if (normRight.Length >= 6)
            {
                target.Add(normRight);
            }
        }
    }

    private static void AddToIndex(Dictionary<string, List<LibraryItemCandidate>> index, string key, LibraryItemCandidate item)
    {
        if (!index.TryGetValue(key, out var bucket))
        {
            bucket = [];
            index[key] = bucket;
        }

        if (!bucket.Contains(item))
        {
            bucket.Add(item);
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

    [GeneratedRegex(@"^(?:season\s*\d+|specials)$", RegexOptions.IgnoreCase)]
    private static partial Regex GenericSeasonNameRegex();

    [GeneratedRegex(@"(?:\bseason\s*(?<n1>\d+)|\b(?<n2>\d+)(?:st|nd|rd|th)\s*season|\bdai\s*(?<n3>\d+)\s*ki)\b", RegexOptions.IgnoreCase)]
    private static partial Regex ExplicitSeasonNumberRegex();

    [GeneratedRegex(@"(?:\s+)(?<r>VIII|VII|III|VI|IV|IX|II|V|X)(?:\s*$|\s*[:\-])", RegexOptions.IgnoreCase)]
    private static partial Regex RomanSeasonRegex();

    [GeneratedRegex(@"\s+(?:VIII|VII|III|VI|IV|IX|II|V|X)\s*:", RegexOptions.IgnoreCase)]
    private static partial Regex RomanBeforeColonRegex();

    [GeneratedRegex(@"(?:\s*[:\-–—]?\s*)(?:(?:the\s+)?(?:final|last)\s+season|season\s*\d+|\d+(?:st|nd|rd|th)\s*(?:season|part|cour|half)|part\s*\d+|cour\s*\d+|dai\s*\d+\s*ki|\d+\s*-?\s*ki|s(?:0?[2-9]|1\d|20)|\((?:19|20)\d{2}\)|\(tv\))\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex TrailingSeasonPartRegex();

    [GeneratedRegex(@"\s+(?:VIII|VII|III|VI|IV|IX|II|V|X)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex TrailingRomanNumeralRegex();

    [GeneratedRegex(@"\s+(?<d>[2-9]|1\d|20)\s*$")]
    private static partial Regex TrailingSeasonDigitRegex();

    [GeneratedRegex(@"[\s:\-–—!?]+$")]
    private static partial Regex TrailingSeparatorRegex();

    [GeneratedRegex(@"\s+[-–—]\s*\S")]
    private static partial Regex SubtitleDashSplitRegex();

    private sealed record IndexedCandidate(
        LibraryItemCandidate Item,
        HashSet<string> NormalizedTitles,
        HashSet<string> BaseTitles,
        HashSet<string> NormalizedSeasonNames);
}

using CsMigemo;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Windows.Storage;
#nullable enable
namespace TsubameViewer.Services;

public sealed class MigemoService
{
    public readonly static MigemoService Default = new();
    private readonly Migemo _migemo;

    private MigemoService()
    {
        Assembly assembly = Assembly.GetExecutingAssembly();
        Stream stream = assembly.GetManifestResourceStream("TsubameViewer.Assets.migemo-compact-dict");
        _migemo = new Migemo(stream, RegexOperator.DEFAULT);        
    }

    private string? _lastQuery;
    private Regex? _cachedRegex;

    public static bool TryAddQueryTerms(string query, List<Regex> queryRegexes)
    {
        try
        {
            var generatedRegexes = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                .Select(Query)
                .ToArray();
            queryRegexes.AddRange(generatedRegexes);
            return true;
        }
        catch (ArgumentException ex)
        {
            queryRegexes.Clear();
            Debug.WriteLine($"Failed to create a Migemo regex. Falling back to literal search. {ex.Message}");
            return false;
        }
    }

    public static bool IsMatch(string text, string query, IReadOnlyList<Regex> queryRegexes)
    {
        if (text.Contains(query, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return queryRegexes.Count > 0 && queryRegexes.All(x => x.IsMatch(text));
    }

    public static Regex Query(string q)
    {
        var migemo = Default;
        if (migemo._lastQuery != null
            && migemo._lastQuery.Equals(q, StringComparison.Ordinal)
            && migemo._cachedRegex != null)
        {
            return migemo._cachedRegex;
        }

        migemo._lastQuery = q;
        return migemo._cachedRegex = new Regex(migemo._migemo.Query(q));
    }
}

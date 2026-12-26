using Silo.DbModel.Meta;
using Silo.Providers.Data;

namespace Silo.Providers.Definitions;

/// <summary>
///     The predefined syntaxes, built on the parsers in <see cref="SyntaxParsers" />. A Silo is not given them up front: one
///     is copied in (as a row marked <see cref="SyntaxFlags.Seeded" />, which the Silo can then change or delete) only when
///     the person agrees as it is first used (<see cref="SyntaxOffer" />), or by Restore Defaults.
/// </summary>
public static class SyntaxSeeds
{
    /// <summary>The predefined syntaxes, in the order they are added.</summary>
    public static IReadOnlyList<SyntaxRecord> Defaults { get; } =
        [
            Seed("Timestamp",          "timestamp"),
            Seed("Duration",           "duration"),
            Seed("Guid",               "guid"),
            Seed("Regex",              "regex"),
            Seed("Wildcard",           "wildcard"),
            Seed("IPAddress",          "ipaddress"),
            Seed("IPSubnet",           "ipsubnet"),
            Seed("Version",            "version"),
            Seed("Oid",                "oid"),
            Seed("SecurityIdentifier", "securityidentifier"),
            Seed("JObject",            "jobj", "jobj"),
            Seed("JArray",             "jarr", "jarr"),
            Seed("JToken",             "jtok", "jtok"),
            Seed("Base64",             "base64"),
            Seed("Html",               "html"),
            Seed("Csv",                "csv"),
            Seed("Tsv",                "tsv"),
            Seed("CliArgs",            "cliargs"),
            Seed("CliCommand",         "clicommand")
        ];

    private static SyntaxRecord Seed(string name, string parser, string? alias = null)
    {
        var p = SyntaxParsers.Find(parser) ?? throw new InvalidOperationException($"No built-in parser \"{parser}\".");
        return SyntaxRecord.ForParser(name, p.Key, alias, p.Description, p.Example, SyntaxFlags.Seeded);
    }
}
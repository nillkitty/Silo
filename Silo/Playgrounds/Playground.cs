using Newtonsoft.Json;

namespace Silo.Notebooks;

/// <summary>A playground: code in one language that runs afresh each time, kept in a Silo as JSON.</summary>
public sealed class Playground // : IPlayground
{
    /// <summary>Whether it runs by itself a moment after typing stops.</summary>
    public bool AutoRun { get; set; } = true;

    public string Code     { get; set; } = string.Empty;
    public string Language { get; set; } = NotebookLanguages.Default;
    public string Name     { get; set; } = "Playground";

    public string ToJson()
    {
        return JsonConvert.SerializeObject(this, Formatting.Indented);
    }

    public static Playground FromJson(string json, string name)
    {
        var playground = JsonConvert.DeserializeObject<Playground>(json) ?? new Playground();
        playground.Name = name;
        return playground;
    }

    /// <summary>What a new playground starts with, so it shows what it does on the first run.</summary>
    public static string Sample(string language)
    {
        return language switch
               {
                   "sql"        => "SELECT range AS n, n * n AS square\nFROM range(1, 11);",
                   "powershell" => "Get-Process | Sort-Object CPU -Descending | Select-Object -First 10 Name, Id, CPU",
                   "fsharp"     => "[ for n in 1 .. 10 -> n, n * n ]",
                   _            => "Enumerable.Range(1, 10).Select(n => new { n, Square = n * n })"
               };
    }
}
using System.Runtime.CompilerServices;
using Serilog;
using Silo.Providers.Data;

namespace Silo.Providers.Definitions;

/// <summary>
///     Finds a syntax by name or alias: the Silo's own, or else a predefined one (<see cref="SyntaxSeeds" />). Silos are not
///     given the predefined syntaxes up front; the first time one is used, the person is asked whether to copy it into the
///     Silo (<see cref="AskToCopy" />). Either way it is used. The answer is kept for the session, per Silo and syntax.
/// </summary>
public static class SyntaxOffer
{
    private static readonly ConditionalWeakTable<ISyntaxStore, Dictionary<string, bool>> _answers = new();

    /// <summary>
    ///     Asks whether to copy the predefined syntax into the Silo; true copies it. Set by the app. When it is not set (in
    ///     tests, say), nothing is copied.
    /// </summary>
    public static Func<SyntaxRecord, bool>? AskToCopy { get; set; }

    /// <summary>The predefined syntax with that name or alias (any case), or null.</summary>
    public static SyntaxRecord? Predefined(string nameOrAlias)
    {
        string name = nameOrAlias.Trim();
        return SyntaxSeeds.Defaults.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase)
                                                     || string.Equals(s.Alias, name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    ///     The Silo's syntax with that name or alias; else the predefined one, copied into the Silo first if the person says
    ///     so (a copy that is not made leaves an unsaved record, <see cref="SyntaxRecord.Id" /> 0); else null.
    /// </summary>
    public static SyntaxRecord? Resolve(ISyntaxStore? store, string nameOrAlias)
    {
        if (string.IsNullOrWhiteSpace(nameOrAlias)) return null;
        if (store?.FindSyntax(nameOrAlias.Trim()) is { } own) return own;
        if (Predefined(nameOrAlias) is not { } seed) return null;
        if (store is null) return seed;

        var  answers = _answers.GetOrCreateValue(store);
        bool copy;
        lock (answers)
        {
            if (!answers.TryGetValue(seed.Name, out copy))
            {
                copy                = AskToCopy?.Invoke(seed) ?? false;
                answers[seed.Name]  = copy;
            }
        }

        if (!copy) return seed;

        try
        {
            return store.SaveSyntax(seed);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Copying the predefined syntax {Name} into the Silo failed", seed.Name);
            return seed;
        }
    }
}

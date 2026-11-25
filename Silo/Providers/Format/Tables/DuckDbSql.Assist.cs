using System.Text.RegularExpressions;
using Silo.Providers.Script;
using Silo.Ui.Panes;

namespace Silo.Providers.Format.Tables;

public sealed partial class DuckDbSql
{
    /// <summary>
    ///     The SQL context's help with code (<see cref="IScriptAssist" />), from the context's own database, so the tables earlier runs
    ///     made are known: DuckDB's <c>sql_auto_complete</c> (keywords, tables, columns, functions, file names), the tables and columns as
    ///     a fallback, and each statement bound with <c>EXPLAIN</c> (parsed and checked against the catalog, never run) for its problems.
    /// </summary>
    private sealed partial class DuckDbSqlContext : IScriptAssist
    {
        private static readonly string[] Keywords =
        [
            "SELECT", "FROM", "WHERE", "GROUP BY", "ORDER BY", "HAVING", "LIMIT", "JOIN", "LEFT JOIN", "ON", "AS", "AND", "OR", "NOT", "IN", "IS NULL",
            "LIKE", "CASE", "WHEN", "THEN", "ELSE", "END", "DISTINCT", "UNION ALL", "WITH", "CREATE TABLE", "CREATE VIEW", "INSERT INTO", "VALUES",
            "UPDATE", "DELETE FROM", "DROP TABLE", "DESCRIBE", "SUMMARIZE", "PIVOT", "UNPIVOT", "ATTACH", "COPY", "QUALIFY", "OVER", "PARTITION BY"
        ];

        /// <summary>The statements EXPLAIN cannot take (they are not checked).</summary>
        private static readonly HashSet<string> NotExplained =
        [
            "SET", "RESET", "ATTACH", "DETACH", "INSTALL", "LOAD", "USE", "PRAGMA", "COPY", "EXPORT", "IMPORT", "CALL", "BEGIN", "COMMIT", "ROLLBACK",
            "ABORT", "CHECKPOINT", "FORCE", "VACUUM", "ALTER", "DROP", "TRUNCATE", "COMMENT", "EXPLAIN", "ANALYZE", "PREPARE", "EXECUTE", "DEALLOCATE"
        ];

        private bool? _autoComplete; // whether sql_auto_complete is there (null until tried)

        /// <summary>Runs <paramref name="read" /> on the connection when it is free within a moment; the default when it is not.</summary>
        private T Using<T>(Func<T> read, T fallback)
        {
            if (IsRunning || !Monitor.TryEnter(_lock, 150)) return fallback;
            try
            {
                return read();
            }
            catch (Exception ex)
            {
                Serilog.Log.Debug(ex, "The SQL assist failed");
                return fallback;
            }
            finally
            {
                Monitor.Exit(_lock);
            }
        }

        public CompletionSet Complete(string code, int position, CancellationToken cancel = default)
        {
            position = Math.Clamp(position, 0, code.Length);
            int start = ScriptAssistText.WordStart(code, position);
            return Using(() =>
                         {
                             var entries = new List<CompletionEntry>();
                             int replaceFrom = start;

                             if (_autoComplete != false)
                                 try
                                 {
                                     var (_, rows) = DuckDb.Query(_conn, $"SELECT suggestion, suggestion_start FROM sql_auto_complete({DuckDb.Literal(code[..position])}) LIMIT 200");
                                     _autoComplete = true;
                                     foreach (var row in rows)
                                         entries.Add(new CompletionEntry(row[0], LooksLikeKeyword(row[0]) ? CompletionKind.Keyword : CompletionKind.Other));
                                     if (rows.Count > 0 && int.TryParse(rows[0][1], out int from)) replaceFrom = Math.Clamp(from, 0, position);
                                 }
                                 catch (Exception)
                                 {
                                     _autoComplete = false; // not in this DuckDB: the catalog and the keywords will do
                                 }

                             // the tables and columns there are now (also what sql_auto_complete does not reach)
                             var (_, tables) = DuckDb.Query(_conn, "SELECT table_name FROM duckdb_tables() UNION SELECT view_name FROM duckdb_views() WHERE NOT internal");
                             foreach (var t in tables) entries.Add(new CompletionEntry(t[0], CompletionKind.Table, "table"));
                             var (_, columns) = DuckDb.Query(_conn, "SELECT DISTINCT column_name, table_name, data_type FROM duckdb_columns() WHERE NOT internal LIMIT 500");
                             foreach (var c in columns) entries.Add(new CompletionEntry(c[0], CompletionKind.Column, $"{c[1]}.{c[0]} {c[2]}"));
                             if (_autoComplete != true) entries.AddRange(Keywords.Select(k => new CompletionEntry(k, CompletionKind.Keyword)));

                             return new CompletionSet(replaceFrom, entries.DistinctBy(e => e.Text, StringComparer.OrdinalIgnoreCase).ToList());
                         }, CompletionSet.None);
        }

        private static bool LooksLikeKeyword(string text) => text.Length > 1 && text.All(c => char.IsUpper(c) || c == ' ' || c == '_');

        public IReadOnlyList<ScriptIssue> Check(string code, CancellationToken cancel = default)
        {
            var statements = Split(code);
            return Using(() =>
                         {
                             var issues = new List<ScriptIssue>();
                             bool madeSomething = false;
                             foreach (var (start, text) in statements)
                             {
                                 cancel.ThrowIfCancellationRequested();
                                 string trimmed = text.TrimStart();
                                 string verb = trimmed.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.ToUpperInvariant() ?? string.Empty;
                                 try
                                 {
                                     // every statement is bound, save the kinds EXPLAIN does not take (a misspelt verb is bound, and fails to parse)
                                     if (!NotExplained.Contains(verb)) DuckDb.Execute(_conn, "EXPLAIN " + trimmed);
                                 }
                                 catch (Exception ex)
                                 {
                                     string message = ex.Message;
                                     bool parser  = message.Contains("Parser Error", StringComparison.OrdinalIgnoreCase);
                                     bool catalog = message.Contains("Catalog Error", StringComparison.OrdinalIgnoreCase) || message.Contains("Binder Error", StringComparison.OrdinalIgnoreCase);
                                     // a table an earlier statement of the same code makes is not there yet: only what is wrong whatever ran first is told
                                     if (parser || catalog && !madeSomething)
                                     {
                                         var (offset, length) = Place(text, message);
                                         issues.Add(new ScriptIssue(ProblemSeverity.Error, FirstLine(message), start + offset, length));
                                     }
                                 }

                                 if (verb is "CREATE" or "ATTACH" or "INSERT" or "ALTER" or "DROP" or "INSTALL" or "LOAD" or "SET" or "USE" or "COPY") madeSomething = true;
                             }

                             return (IReadOnlyList<ScriptIssue>)issues;
                         }, []);
        }

        /// <summary>Where in the statement a DuckDB error points: the text it is "near", else the whole statement.</summary>
        private static (int Offset, int Length) Place(string statement, string message)
        {
            var near = Regex.Match(message, "(?:at or near|column|Table with name|named) \"([^\"]+)\"");
            if (near.Success)
            {
                int at = statement.IndexOf(near.Groups[1].Value, StringComparison.OrdinalIgnoreCase);
                if (at >= 0) return (at, near.Groups[1].Value.Length);
            }

            int lead = statement.Length - statement.TrimStart().Length;
            return (lead, statement.Trim().Length);
        }

        private static string FirstLine(string message)
        {
            int newline = message.IndexOf('\n');
            return (newline < 0 ? message : message[..newline]).Trim();
        }

        /// <summary>The statements of the code, where each starts: split at semicolons outside quotes and comments.</summary>
        internal static IReadOnlyList<(int Start, string Text)> Split(string code)
        {
            var statements = new List<(int, string)>();
            int start = 0;
            char quote = '\0';
            for (int i = 0; i < code.Length; i++)
            {
                char c = code[i];
                if (quote != '\0')
                {
                    if (c == quote) quote = '\0';
                }
                else if (c is '\'' or '"')
                {
                    quote = c;
                }
                else if (c == '-' && i + 1 < code.Length && code[i + 1] == '-')
                {
                    while (i < code.Length && code[i] != '\n') i++;
                }
                else if (c == '/' && i + 1 < code.Length && code[i + 1] == '*')
                {
                    int end = code.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    i = end < 0 ? code.Length : end + 1;
                }
                else if (c == ';')
                {
                    if (code[start..i].Trim().Length > 0) statements.Add((start, code[start..i]));
                    start = i + 1;
                }
            }

            if (start < code.Length && code[start..].Trim().Length > 0) statements.Add((start, code[start..]));
            return statements;
        }
    }
}

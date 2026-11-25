using System.Windows.Controls;
using Silo.Contracts.ConnectorServices;
using Silo.Providers;
using Silo.Ui.Windows.Connecting;
using Telefrag.DI;

namespace Silo.Connectors.Sql;

/// <summary>
///     Connects to SQL Server: <c>sqlserver://host[:port][/database]</c> (<c>mssql:</c> and <c>sql:</c> too; see
///     <see cref="SqlSettings" /> for the query parameters). A credential is optional: without one the connection signs in as the
///     Windows user. When it does that is the connection's choice (the <c>winauth</c> parameter, picked on the setup page), else
///     this connector's <see cref="WinAuthFlags" />.
/// </summary>
[Singleton(typeof(IConnector))]
public class SqlConnector : ConnectorBase<SqlConnection, SqlState>, IAuthenticatable, IWindowsAuthenticatable, IUriConnector
{
    public const string Scheme = "sqlserver";

    public string DisplayName => "SQL Server";

    public string? Description => "A SQL Server instance: its databases, schemas, tables, views, routines and columns";

    /// <summary>A credential is optional: the Windows user signs in without one.</summary>
    public ConnectorAuthFlags AuthFlags { get; set; } = ConnectorAuthFlags.None;

    /// <summary>When a connection that does not say (no <c>winauth</c> parameter) signs in as the Windows user.</summary>
    public WinAuthFlags WinAuthFlags { get; set; } = SqlSettings.DefaultWinAuth;

    protected override IConnection OnCreateConnection(ConnectionRequest crq)
    {
        var uri = crq.Required().RequestedUri ?? throw new NotSupportedException("The request names no server.");
        if (Validate(uri) is { } problem) throw new NotSupportedException(problem);

        // a credential picked on the setup page goes along in the metadata, where the connection looks for it
        if (crq.Credential is { } credential && !crq.Metadata.Contains(credential)) crq.Metadata.Add(credential);
        return new SqlConnection(this, uri, crq);
    }

    protected override IConnectorSetup OnCreateSetup(ConnectorSetupContext context) => new SqlSetup(this);

    public UriSchemeScope HandlesScheme(string scheme)
    {
        return scheme?.ToLowerInvariant() switch
               {
                   Scheme or "mssql" => UriSchemeScope.WellKnown,
                   "sql"             => UriSchemeScope.Private,
                   _                 => UriSchemeScope.Unknown
               };
    }

    public string? Validate(Uri uri)
    {
        if (!uri.IsAbsoluteUri || HandlesScheme(uri.Scheme) == UriSchemeScope.Unknown) return "A SQL Server address starts with sqlserver://";
        if (uri.Host.Length == 0) return "Name the server: sqlserver://host, sqlserver://host:1433 or sqlserver://host?instance=NAME";
        if (SqlSettings.Query(uri).TryGetValue("winauth", out string? value) && SqlSettings.WinAuthFromUri(uri) is null)
            return $"winauth={value} is not one of: {string.Join(", ", SqlSettings.WinAuthChoices.Select(c => c.Value))}";
        return null;
    }

    /// <summary>
    ///     What the person types, as a URI: a URI as it is; otherwise a server the way SQL tools write it -- <c>host</c>,
    ///     <c>host,port</c>, <c>host\instance</c>, <c>host/database</c> -- as a <c>sqlserver:</c> URI. Null for nothing.
    /// </summary>
    public static string? Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;

        text = text.Trim();
        if (text.Contains("://")) return text;

        string? database = null;
        int slash = text.IndexOf('/');
        if (slash >= 0)
        {
            database = text[(slash + 1)..];
            text     = text[..slash];
        }

        string? instance = null;
        int back = text.IndexOf('\\');
        if (back >= 0)
        {
            instance = text[(back + 1)..];
            text     = text[..back];
        }

        text = text.Replace(',', ':'); // host,port
        if (text is "." or "(local)") text = "localhost";

        return $"{Scheme}://{text}/{Uri.EscapeDataString(database ?? string.Empty)}{(instance is { Length: > 0 } ? "?instance=" + Uri.EscapeDataString(instance) : string.Empty)}";
    }
}

/// <summary>The SQL Server setup page: the server, and when to sign in as the Windows user (written into the URI as <c>winauth</c>).</summary>
internal sealed class SqlSetup : IConnectorSetup
{
    private readonly UriFieldSetup _server;
    private readonly ComboBox      _winAuth = new() { Margin = new Thickness(0, 4, 0, 0) };

    public SqlSetup(SqlConnector connector)
    {
        _server = new UriFieldSetup(connector, text => UriRules.Check(SqlConnector.Normalize(text), [connector], UriRules.AnyScope), "Server",
                                    @"Examples:  dbserver    dbserver\SQLEXPRESS    dbserver,14330/Sales    sqlserver://dbserver/Sales?encrypt=true&trust=true");
        _server.StateChanged += (_, _) => StateChanged?.Invoke(this, EventArgs.Empty);

        foreach (var choice in SqlSettings.WinAuthChoices) _winAuth.Items.Add(choice.Label);
        // a connector set to something other than the usual starts the page at its choice
        int current = SqlSettings.WinAuthChoices.ToList().FindIndex(c => c.Flags == connector.WinAuthFlags);
        _winAuth.SelectedIndex = Math.Max(0, current);

        var panel = new StackPanel();
        panel.Children.Add(_server.View);
        var sign = new StackPanel { Margin = new Thickness(12, 0, 12, 0) };
        sign.Children.Add(new TextBlock { Text = "Windows sign-in", Margin = new Thickness(0, 4, 0, 0) });
        sign.Children.Add(_winAuth);
        panel.Children.Add(sign);
        View = panel;
    }

    public UIElement View { get; }

    public bool IsValid => _server.IsValid;

    public string? Problem => _server.Problem;

    public string SuggestedName => _server.SuggestedName;

    public event EventHandler? StateChanged;

    public ConnectionRequest BuildRequest()
    {
        var request = _server.BuildRequest();
        string value = SqlSettings.WinAuthChoices[Math.Max(0, _winAuth.SelectedIndex)].Value;
        request.RequestedUri = SqlSettings.WithWinAuth(request.RequestedUri!, value);
        return request;
    }
}

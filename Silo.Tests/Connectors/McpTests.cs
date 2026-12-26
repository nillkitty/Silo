using System.Text.Json.Nodes;
using Silo.Connectors.Web.Mcp;

namespace Silo.Tests.Connectors;

/// <summary>The MCP client session (over a transport that answers like a server would) and the handshake of Silo's own server.</summary>
public class McpTests
{
    /// <summary>A server in memory: answers the handshake and a tool list.</summary>
    private sealed class FakeServer : McpTransport
    {
        public override Task StartAsync(CancellationToken cancel) => Task.CompletedTask;

        public override Task SendAsync(JsonNode message, CancellationToken cancel)
        {
            var request = message.AsObject();
            if (request["id"] is null) return Task.CompletedTask; // a notification

            JsonObject result = request["method"]!.GetValue<string>() switch
                                {
                                    "initialize" => new JsonObject
                                                    {
                                                        ["protocolVersion"] = "2025-06-18",
                                                        ["capabilities"]    = new JsonObject { ["tools"] = new JsonObject() },
                                                        ["serverInfo"]      = new JsonObject { ["name"] = "fake", ["version"] = "1" }
                                                    },
                                    "tools/list" => new JsonObject
                                                    {
                                                        ["tools"] = new JsonArray(new JsonObject
                                                                                  {
                                                                                      ["name"]        = "echo",
                                                                                      ["description"] = "Says it back",
                                                                                      ["inputSchema"] = new JsonObject { ["type"] = "object" }
                                                                                  })
                                                    },
                                    _ => throw new InvalidOperationException()
                                };

            Receive(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = request["id"]!.DeepClone(), ["result"] = result });
            return Task.CompletedTask;
        }

        public override ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Test]
    public async Task Session_does_the_handshake_and_lists_tools()
    {
        await using var session = new McpSession(new FakeServer());
        await session.StartAsync();

        Assert.That(session.Server!.ServerInfo.Name, Is.EqualTo("fake"));
        var tools = await session.ListToolsAsync();
        Assert.That(tools.Select(t => t.Name), Is.EqualTo(new[] { "echo" }));
    }

    [Test]
    public async Task Server_handshake_echoes_a_supported_version_and_offers_tools()
    {
        var request = new JsonObject
                      {
                          ["jsonrpc"] = "2.0",
                          ["id"]      = 1,
                          ["method"]  = "initialize",
                          ["params"]  = new JsonObject { ["protocolVersion"] = "2025-03-26" }
                      };

        var reply = await McpServerCore.HandleAsync(request, CancellationToken.None);

        Assert.That(reply!["result"]!["protocolVersion"]!.GetValue<string>(), Is.EqualTo("2025-03-26"));
        Assert.That(reply["result"]!["capabilities"]!["tools"], Is.Not.Null);
    }

    [Test]
    public async Task Server_ignores_notifications_and_rejects_unknown_methods()
    {
        Assert.That(await McpServerCore.HandleAsync(new JsonObject { ["method"] = "notifications/initialized" }, CancellationToken.None), Is.Null);

        var reply = await McpServerCore.HandleAsync(new JsonObject { ["id"] = 7, ["method"] = "nope" }, CancellationToken.None);
        Assert.That(reply!["error"]!["code"]!.GetValue<int>(), Is.EqualTo(-32601));
    }

    [Test]
    public async Task Server_lists_its_tools()
    {
        var reply = await McpServerCore.HandleAsync(new JsonObject { ["id"] = 2, ["method"] = "tools/list" }, CancellationToken.None);

        var names = reply!["result"]!["tools"]!.AsArray().Select(t => t!["name"]!.GetValue<string>()).ToList();
        Assert.That(names, Does.Contain("silo_list_silos").And.Contain("silo_browse"));
    }

    [Test]
    public void Every_registered_action_is_a_tool_with_a_valid_unique_name()
    {
        var registry = new Silo.Actions.ActionRegistry();
        Silo.Scripting.SiloApiActions.Register(registry);
        Silo.Scripting.AgentActions.Register(registry);

        var tools = McpServerCore.ActionTools(registry, true).Select(t => t.Tool).ToList();
        var names = tools.Select(t => t.Name).ToList();

        Assert.That(names, Is.Unique);
        Assert.That(names, Is.All.Matches("^[a-z0-9_]{1,64}$"));
        Assert.That(names, Does.Contain("silo_item_create").And.Contain("silo_diagram_build").And.Contain("silo_app_state").And.Contain("silo_job_run"));

        var build = tools.Single(t => t.Name == "silo_diagram_build");
        Assert.That(build.InputSchema["required"]!.AsArray().Select(r => r!.GetValue<string>()), Is.EquivalentTo(new[] { "Name", "Nodes" }));
        Assert.That(build.InputSchema["properties"]!["Nodes"]!["type"]!.AsArray().Select(t => t!.GetValue<string>()), Does.Contain("array"));
    }

    [Test]
    public void Without_changes_allowed_only_the_tools_that_read_are_listed()
    {
        var registry = new Silo.Actions.ActionRegistry();
        Silo.Scripting.SiloApiActions.Register(registry);
        Silo.Scripting.AgentActions.Register(registry);

        var tools = McpServerCore.ActionTools(registry, false).Select(t => t.Tool).ToList();

        Assert.That(tools.Select(t => t.Name), Does.Contain("silo_item_list").And.Not.Contain("silo_item_create").And.Not.Contain("silo_silo_close"));
        Assert.That(tools.All(t => t.Annotations!["readOnlyHint"]!.GetValue<bool>()));
    }

    [Test]
    public void Action_names_become_tool_names()
    {
        Assert.That(McpServerCore.ToolName("Item.Create"), Is.EqualTo("silo_item_create"));
        Assert.That(McpServerCore.ToolName("Connector.ForAddress"), Is.EqualTo("silo_connector_foraddress"));
    }
}

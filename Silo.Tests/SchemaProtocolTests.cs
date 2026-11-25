using System.Text;
using Silo.Labs.Schemas;

namespace Silo.Tests;

/// <summary>Protocols in the Schema Lab: ids hashed by the protocol's rules (TL, Telefrag.Storage), TL read and written, and the checks.</summary>
public class SchemaProtocolTests
{
    private static SchemaDraft Read(string tl, ProtocolRules? rules = null, string style = ProtocolRules.TlStyle)
    {
        var draft = new SchemaDraft();
        ProtocolRules.Apply(draft.Add(ConstructKind.Protocol, "P"), style);
        var problems = TlText.Read(tl, draft, rules ?? ProtocolRules.Of(draft));
        Assert.That(problems, Is.Empty);
        return draft;
    }

    private static string IdOf(SchemaDraft draft, string name) =>
        ProtocolHash.Computed(draft.Items.First(i => i.IsCombinator() && i.Name == name), ProtocolRules.Of(draft))!.Value.ToString("x8");

    [Test]
    public void TheCrcIsTheStandardOne()
    {
        Assert.Multiple(() =>
                        {
                            Assert.That(ProtocolHash.Crc32(Encoding.ASCII.GetBytes("123456789")), Is.EqualTo(0xCBF43926u));
                            // a different polynomial (CRC-32C) is a different CRC
                            Assert.That(ProtocolHash.Crc32(Encoding.ASCII.GetBytes("123456789"), 0x82F63B78), Is.EqualTo(0xE3069283u));
                        });
    }

    [Test]
    public void TlIdsAreWhatMtProtoHas()
    {
        var draft = Read("""
                         boolFalse#bc799737 = Bool;
                         boolTrue#997275b5 = Bool;
                         vector#1cb5c415 {t:Type} # [ t ] = Vector t;
                         msgs_ack#62d6b459 msg_ids:Vector<long> = MsgsAck;
                         """);

        Assert.Multiple(() =>
                        {
                            Assert.That(IdOf(draft, "boolFalse"), Is.EqualTo("bc799737"));
                            Assert.That(IdOf(draft, "boolTrue"), Is.EqualTo("997275b5"));
                            Assert.That(IdOf(draft, "vector"), Is.EqualTo("1cb5c415"), "generics are hashed without their braces");
                            Assert.That(IdOf(draft, "msgs_ack"), Is.EqualTo("62d6b459"));
                            Assert.That(ProtocolHash.HashInput(draft.Find(ConstructKind.Constructor, "msgs_ack")!, ProtocolRules.Of(draft)), Is.EqualTo("msgs_ack msg_ids:Vector long = MsgsAck"));
                            Assert.That(SchemaCheck.Validate(draft).Where(p => p.Severity == SchemaSeverity.Error), Is.Empty);
                        });
    }

    [Test]
    public void StorageIdsAreWhatTelefragStorageHashes()
    {
        var draft = Read("customer id:Int64 name:String created:DateTime = Customer", style: ProtocolRules.StorageStyle);
        var customer = draft.Find(ConstructKind.Constructor, "customer")!;
        customer.Set("owner", "contoso.customer");
        var rules = ProtocolRules.Of(draft);

        // StorageCombinator.CRCDeclaration: the owning type's storage name in lower case, then the field types
        const string declaration = "contoso.customer Int64 String DateTime";
        Assert.Multiple(() =>
                        {
                            Assert.That(ProtocolHash.HashInput(customer, rules), Is.EqualTo(declaration));
                            Assert.That(ProtocolHash.Computed(customer, rules), Is.EqualTo(Telefrag.Common.Crc32.Compute(Encoding.UTF8.GetBytes(declaration))));
                            Assert.That(ProtocolHash.Declaration(customer, rules), Does.EndWith("= Customer").And.Not.EndWith(";"));
                        });
    }

    [Test]
    public void EveryRuleIsASetting()
    {
        var draft = Read("ping ping_id:long = Pong;");
        var rules = draft.Find(ConstructKind.Protocol, "P")!;
        string tl = IdOf(draft, "ping");

        rules.Set("hashInput", "{name:upper}|{types}|{layer}");
        rules.Set("layer", "7");
        Assert.That(ProtocolHash.HashInput(draft.Find(ConstructKind.Constructor, "ping")!, ProtocolRules.Of(draft)), Is.EqualTo("PING|long|7"));

        rules.Set("hashInput", "{name} {generics} {params} = {result}");
        rules.Set("layer", null);
        rules.Set("seed", "00000000");
        Assert.Multiple(() =>
                        {
                            Assert.That(IdOf(draft, "ping"), Is.Not.EqualTo(tl), "another seed, another id");
                            rules.Set("seed", "FFFFFFFF");
                            Assert.That(IdOf(draft, "ping"), Is.EqualTo(tl));
                            rules.Set("hash", "None");
                            Assert.That(ProtocolHash.Computed(draft.Find(ConstructKind.Constructor, "ping")!, ProtocolRules.Of(draft)), Is.Null);
                            Assert.That(SchemaCheck.Validate(draft).Select(p => p.Text), Has.Some.Contains("no id"));
                        });
    }

    [Test]
    public void TlIsReadAndWrittenBack()
    {
        const string tl = """
                          // a comment
                          user#d23c81a3 flags:# self:flags.10?true id:long first_name:flags.1?string = User;
                          userEmpty#d3bc4b7a id:long = User;
                          ---functions---
                          users.getUsers#0d91a548 id:Vector<InputUser>
                              = Vector<User>;
                          """;
        var draft = Read(tl);
        var user  = draft.Find(ConstructKind.Constructor, "user")!;
        var get   = draft.Find(ConstructKind.Function, "users.getUsers")!;

        Assert.Multiple(() =>
                        {
                            Assert.That(user.Get("result"), Is.EqualTo("User"));
                            Assert.That(user.Values.Select(v => $"{v.Name}:{v.Value}"), Is.EqualTo(new[] { "flags:#", "self:flags.10?true", "id:long", "first_name:flags.1?string" }));
                            Assert.That(get.Get("result"), Is.EqualTo("Vector<User>"), "a declaration may run over lines");
                            Assert.That(get.Get("id"), Is.EqualTo("0d91a548"));
                        });

        string written = TlText.Write(draft);
        var again = Read(written);
        Assert.Multiple(() =>
                        {
                            Assert.That(written, Does.Contain("---functions---"));
                            Assert.That(written, Does.Contain("user#d23c81a3 flags:# self:flags.10?true id:long first_name:flags.1?string = User;"));
                            Assert.That(again.Items.Where(i => i.IsCombinator()).Select(i => ProtocolHash.Declaration(i, ProtocolRules.Of(again))),
                                        Is.EqualTo(draft.Items.Where(i => i.IsCombinator()).Select(i => ProtocolHash.Declaration(i, ProtocolRules.Of(draft)))));
                        });
    }

    [Test]
    public void TheChecksFindWhatIsWrong()
    {
        var draft = Read("""
                         a#00000001 x:flags.0?int flags:# = A;
                         b#00000001 y:Nowhere = A;
                         ---functions---
                         get = Missing;
                         """);
        var texts = SchemaCheck.Validate(draft).Select(p => p.Text).ToList();
        Assert.Multiple(() =>
                        {
                            Assert.That(texts, Has.Some.Contains("flags:# does not come before it"));
                            Assert.That(texts, Has.Some.Contains("is constructor a's too"));
                            Assert.That(texts, Has.Some.Contains("Nothing builds the type Nowhere"));
                            Assert.That(texts, Has.Some.Contains("Nothing builds the type Missing it returns"));
                            Assert.That(texts, Has.Some.Contains("is not the"), "an id written by hand that the rules would not hash");
                        });
    }

    [Test]
    public void TheTypeDiagramFollowsWhatUsesWhat()
    {
        var draft = Read("""
                         photo id:long = Photo;
                         user id:long photo:Photo = User;
                         ---functions---
                         users.get id:long = User;
                         """);
        var graph = TypeGraph.Of(draft);
        var layers = graph.Layers();
        Assert.Multiple(() =>
                        {
                            Assert.That(graph.Nodes.Select(n => n.Key), Is.EquivalentTo(new[] { "Photo", "User", "fn:users" }));
                            Assert.That(graph.Edges, Does.Contain(("User", "Photo", "uses")).And.Contain(("fn:users", "User", "returns")));
                            Assert.That(layers[0].Select(n => n.Key), Is.EqualTo(new[] { "fn:users" }));
                            Assert.That(layers[^1].Select(n => n.Key), Is.EqualTo(new[] { "Photo" }));
                        });
    }

    [Test]
    public void TheProtocolIsWrittenAsCSharp()
    {
        var draft = Read("""
                         user#d23c81a3 flags:# id:long name:flags.0?string = User;
                         ---functions---
                         users.get#11111111 id:long = User;
                         """);
        string cs = TlText.CSharp(draft);
        Assert.Multiple(() =>
                        {
                            Assert.That(cs, Does.Contain("public abstract record User;"));
                            Assert.That(cs, Does.Contain("public sealed record User(long Id, string? Name) : User"));
                            Assert.That(cs, Does.Contain("public const uint Id = 0xd23c81a3;"));
                            Assert.That(cs, Does.Contain("public sealed record UsersGet(long Id) : ITlFunction<User>"));
                        });
    }

    [Test]
    public void TheTemplatesAreWholeProtocols()
    {
        foreach (var (title, make) in SchemaLibrary.Templates.Where(t => t.Title.StartsWith("MTProto") || t.Title.StartsWith("Telefrag")))
        {
            var draft = make();
            Assert.That(draft.Items.Count(i => i.IsCombinator()), Is.GreaterThan(3), title);
            Assert.That(SchemaCheck.Validate(draft).Where(p => p.Severity == SchemaSeverity.Error).Select(p => p.Text), Is.Empty, title);
        }
    }
}

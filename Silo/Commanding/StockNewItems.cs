using Silo.Bindings;
using Silo.Certificates;
using Silo.Drawio;
using Silo.Model;
using Silo.Notebooks;
using Silo.Providers.Data;
using Silo.Providers.Data.Validation;
using Silo.Tabular;
using Silo.TextEditing;
using Silo.Typing;
using Silo.Views.SyncViews;

namespace Silo.Commanding;

// The kinds of thing a Silo holds, for the New menu (see NewItems): each class is found by its type, so adding one here (or in a
// plugin) is all it takes for it to be listed in the Silo menu and in the right-click menu of the folders it says it goes in.

// ---- Documents --------------------------------------------------------------------------------------------------------------

public sealed class NewNotebook : NewItemType
{
    public override string  Header   => "_Notebook";
    public override string? IconKey  => NotebookIcons.Notebook;
    public override string? ToolTip  => "A notebook of text and code cells (C#, F#, PowerShell, SQL), kept in the Silo";
    public override int     Order    => 0;

    public override IReadOnlyCollection<string> Locations => [NewLocations.Notebooks];

    public override bool IsAvailable(OpenSilo silo) => SiloDocuments.StoreOf(silo) is not null;

    public override void Create(OpenSilo silo) => NotebookDocuments.New();
}

public sealed class NewPlayground : NewItemType
{
    public override string  Header  => "_Playground";
    public override string? IconKey => NotebookIcons.Playground;
    public override string? ToolTip => "Code in one language that runs as you type, kept in the Silo";
    public override int     Order   => 1;

    public override IReadOnlyCollection<string> Locations => [NewLocations.Playgrounds];

    public override bool IsAvailable(OpenSilo silo) => SiloDocuments.StoreOf(silo) is not null;

    public override IReadOnlyList<NewItemVariant> Variants(OpenSilo silo) =>
        NotebookLanguages.Runnable.Select(l => new NewItemVariant(l.Id, "_" + l.DisplayName, () => PlaygroundDocuments.New(l.Id), $"A {l.DisplayName} playground")).ToList();
}

public sealed class NewScript : NewItemType
{
    public override string  Header  => "_Script";
    public override string? IconKey => SiloDocumentKind.Scripts.IconKey;
    public override string? ToolTip => "A script kept in the Silo, edited in the text editor";
    public override int     Order   => 2;

    public override IReadOnlyCollection<string> Locations => [NewLocations.Scripts];

    public override bool IsAvailable(OpenSilo silo) => SiloDocuments.StoreOf(silo) is not null;

    public override IReadOnlyList<NewItemVariant> Variants(OpenSilo silo) =>
        TextLanguages.Scripts.Select(l => new NewItemVariant(l.ToString(), "_" + l.DisplayName(),
                                                              () => SiloTextDocuments.New(silo, SiloDocumentKind.Scripts, l, l.DisplayName() + " Script"),
                                                              $"A {l.DisplayName()} script")).ToList();
}

public sealed class NewTextSnippet : NewItemType
{
    public override string  Header  => "_Text Snippet";
    public override string? IconKey => SiloDocumentKind.Snippets.IconKey;
    public override string? ToolTip => "A piece of plain text kept in the Silo, edited in the text editor";
    public override int     Order   => 3;

    public override IReadOnlyCollection<string> Locations => [NewLocations.Snippets];

    public override bool IsAvailable(OpenSilo silo) => SiloDocuments.StoreOf(silo) is not null;

    public override void Create(OpenSilo silo) => SiloTextDocuments.New(silo, SiloDocumentKind.Snippets, TextLanguage.PlainText);
}

public sealed class NewDiagram : NewItemType
{
    public override string  Header  => "_Diagram...";
    public override string? IconKey => "FlowDiagram";
    public override string? ToolTip => "An empty draw.io diagram in the Silo, opened";
    public override int     Order   => 4;

    public override IReadOnlyCollection<string> Locations => [NewLocations.Diagrams];

    public override bool IsAvailable(OpenSilo silo) => silo.Data is IDiagramStore;

    public override void Create(OpenSilo silo) => DiagramActions.New(silo);
}

// ---- Data -------------------------------------------------------------------------------------------------------------------

public sealed class NewTable : NewItemType
{
    public override string  Header   => "_Table";
    public override string? IconKey  => "TbTable";
    public override string? ToolTip  => "Type data into a new table that lives in this Silo";
    public override string  Category => NewCategories.Data;

    public override IReadOnlyCollection<string> Locations => [NewLocations.Tables];

    public override bool IsAvailable(OpenSilo silo) => silo.Data is ITableStore;

    public override IReadOnlyList<NewItemVariant> Variants(OpenSilo silo) =>
    [
        new("rich", "_Rich Text", () => TableEditors.CreateAndOpen(silo, TableTemplate.RichText), "A table whose every column is rich text (bold, italic, code, links)"),
        new("plain", "_Plain Text", () => TableEditors.CreateAndOpen(silo, TableTemplate.PlainText), "A table whose every column is literal text"),
        new("typed", "T_yped Columns", () => TableEditors.CreateAndOpen(silo, TableTemplate.Typed), "Starts with a text, a number and a date column; change each column's type as needed"),
        new("clipboard", "From _Clipboard...", () => TablePaste.AsNewTable(silo), "A table made of the table or text on the clipboard (Excel, a web page, CSV...)")
    ];
}

public sealed class NewDataBinding : NewItemType
{
    public override string  Header   => "Data _Binding...";
    public override string? IconKey  => "DataBinding";
    public override string? ToolTip  => "A live value sampled while the Silo is open, for {bind:Name} in diagrams";
    public override string  Category => NewCategories.Data;
    public override int     Order    => 1;

    public override IReadOnlyCollection<string> Locations => [NewLocations.Bindings];

    public override bool IsAvailable(OpenSilo silo) => silo.Data is IDataBindingStore;

    public override void Create(OpenSilo silo) => DataBindingActions.New(silo);
}

public sealed class NewAddressSpace : NewItemType
{
    public override string  Header   => "_Address Space";
    public override string? IconKey  => "Network";
    public override string? ToolTip  => "Browse the IPv4 and IPv6 address space, or the domain names, as a tree";
    public override string  Category => NewCategories.Data;
    public override int     Order    => 2;

    public override IReadOnlyCollection<string> Locations => [];

    public override bool CanCreate(OpenSilo silo) => silo.Commands.AddAddressSpace.CanExecute(null);

    public override IReadOnlyList<NewItemVariant> Variants(OpenSilo silo)
    {
        NewItemVariant Space(string key, string header, string? tip) => new(key, header, () => silo.Commands.AddAddressSpace.Execute(key), tip);
        return
        [
            Space("4", "_IPv4", "0.0.0.0/0 and everything below it: registries, reserved blocks, reverse DNS, WHOIS"),
            Space("6", "IPv_6", "::/0 and everything below it: registries, reserved blocks, reverse DNS, WHOIS"),
            Space("both", "IPv4 and IPv6 _Both", null),
            Space("dns", "_Domain Names", "The root zone, top-level domains and the names you go to, with their records (A, MX, NS, TXT, DNSSEC...)")
        ];
    }
}

public sealed class NewMetaverseType : NewItemType
{
    public override string  Header   => "_Metaverse Type...";
    public override string? IconKey  => "Cube";
    public override string? ToolTip  => "A type of object in the Silo's Metaverse, that sync jobs map Worlds' objects to";
    public override string  Category => NewCategories.Data;
    public override int     Order    => 3;

    public override IReadOnlyCollection<string> Locations => [];

    public override bool IsAvailable(OpenSilo silo) => silo.Data is IDatabaseProvider and IEntityStore;

    public override void Create(OpenSilo silo) => SyncJobs.NewType(silo);
}

// ---- Types ------------------------------------------------------------------------------------------------------------------

public sealed class NewEnum : NewItemType
{
    public override string  Header   => "_Enum...";
    public override string? IconKey  => "Checklist";
    public override string? ToolTip  => "A named set of known values (enum:Name)";
    public override string  Category => NewCategories.Types;

    public override IReadOnlyCollection<string> Locations => [NewLocations.Types, NewLocations.Enums];

    public override bool IsAvailable(OpenSilo silo) => silo.Data is IEnumStore;

    public override void Create(OpenSilo silo) => DefinitionActions.NewEnum(silo);
}

public sealed class NewSyntax : NewItemType
{
    public override string  Header   => "S_yntax...";
    public override string? IconKey  => "Code";
    public override string? ToolTip  => "Rules for checking a string and turning it into an object (syntax:Name)";
    public override string  Category => NewCategories.Types;
    public override int     Order    => 1;

    public override IReadOnlyCollection<string> Locations => [NewLocations.Types, NewLocations.Syntaxes];

    public override bool IsAvailable(OpenSilo silo) => silo.Data is ISyntaxStore;

    public override void Create(OpenSilo silo) => DefinitionActions.NewSyntax(silo);
}

// ---- Security ---------------------------------------------------------------------------------------------------------------

public sealed class NewKeypair : NewItemType
{
    public override string  Header   => "_Keypair...";
    public override string? IconKey  => CertificateInfo.KeypairIcon;
    public override string? ToolTip  => "A new private key with a self-signed certificate, or a self-signed root certificate authority";
    public override string  Category => NewCategories.Security;

    public override IReadOnlyCollection<string> Locations => [NewLocations.Keypairs];

    public override void Create(OpenSilo silo) => CertificateActions.GenerateNew(silo);
}

public sealed class NewCredential : NewItemType
{
    public override string  Header   => "C_redential...";
    public override string? IconKey  => "Key";
    public override string? ToolTip  => "A user name and secret a connection signs in with";
    public override string  Category => NewCategories.Security;
    public override int     Order    => 1;

    public override IReadOnlyCollection<string> Locations => [];

    public override bool CanCreate(OpenSilo silo) => silo.Commands.NewCredential.CanExecute(null);

    public override void Create(OpenSilo silo) => silo.Commands.NewCredential.Execute(null);
}

// ---- Connections ------------------------------------------------------------------------------------------------------------

public sealed class NewConnection : NewItemType
{
    public override string  Header   => "_Connection...";
    public override string? IconKey  => "Plug";
    public override string? ToolTip  => "Connect the Silo to a database, a service, a folder... (Ctrl+Shift+N)";
    public override string  Category => NewCategories.Connections;

    public override IReadOnlyCollection<string> Locations => [];

    public override bool CanCreate(OpenSilo silo) => silo.Commands.NewConnection.CanExecute(null);

    public override void Create(OpenSilo silo) => silo.Commands.NewConnection.Execute(null);
}

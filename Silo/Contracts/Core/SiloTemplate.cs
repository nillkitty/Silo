using Silo.DbModel;

namespace Silo.Contracts.Core;

public class SiloTemplate : Element
{
    public List<Placeholder> Placeholders { get; } = [];
}
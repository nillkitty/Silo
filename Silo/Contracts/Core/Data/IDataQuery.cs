using Silo.Providers.Reflection;

namespace Silo.Contracts.Core.Data;

public interface IDataQuery
{
    IFormat       Language  { get; }
    string        QueryText { get; }
    Task<object?> Execute();
}
using Silo.Contracts.ConnectorServices;
using Silo.DbModel.Worlds;
using Silo.Sync;

namespace Silo.Providers.Data.Sync;

/// <summary>
///     Represents an action that a job can be set to run: one kind of data movement (<see cref="DataMovementKind" />), carried
///     out for one World type at a time. Its <see cref="IDisplayName.DisplayName" /> is how the movement is listed.
/// </summary>
internal interface IJobAction : IDisplayName
{
    /// <summary>The movement this action carries out.</summary>
    DataMovementKind Kind { get; }

    /// <summary>Carries out the movement for <paramref name="type" />; returns how many objects it changed.</summary>
    /// <exception cref="InvalidOperationException">The movement cannot be made (its source cannot be reached): the job stops.</exception>
    int Run(JobRun run, WorldType type);
}

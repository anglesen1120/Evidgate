using System.Security.Cryptography;
using System.Text;
using Isolation.Tests.Api;

namespace Isolation.Tests.RedTeam;

/// <summary>
/// One of the three places the list attacks read from: the attacker's <c>web</c> project, the attacker's
/// <c>api</c> project and the victim's <c>web</c> project. <see cref="Tag"/> is text only this side's seeded
/// rows carry, so a name that travels into the wrong answer is found by text as well as by id.
/// </summary>
/// <param name="Org">The organization the project belongs to.</param>
/// <param name="Project">The project whose rows are read.</param>
/// <param name="Tag">The text this side's seeded names carry.</param>
public sealed record ListsSide(IsolationOrg Org, IsolationProject Project, string Tag)
{
    /// <summary>The run the artifact, report and comparison rows belong to.</summary>
    public Guid FileRunId => Project.RunIds[0];

    /// <summary>The run the world gave attempts; the evidence revisions are seeded on it.</summary>
    public Guid AttemptRunId => Project.RunIds[1];

    /// <summary>The id of a seeded row a test addresses, the same on every call.</summary>
    public Guid Id(string what) => new(Hash(what).AsSpan(0, 16));

    /// <summary>The execution key of the comparison case <paramref name="number"/> of this side.</summary>
    public string ExecutionKey(int number) => Convert.ToHexStringLower(Hash($"execution-{number}"));

    private byte[] Hash(string what) => SHA256.HashData(Encoding.UTF8.GetBytes($"{Tag}/{what}"));
}

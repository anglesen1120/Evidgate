namespace Isolation.Tests.RedTeam;

public partial class RedTeamFixture
{
    /// <summary>The attacker's project every list probe reads.</summary>
    public ListsSide ListsHome => new(Attacker, HomeProject, "rtl-home");

    /// <summary>The attacker's other project: same org, so row level security does not separate it.</summary>
    public ListsSide ListsSibling => new(Attacker, SiblingProject, "rtl-sibling");

    /// <summary>The victim's project.</summary>
    public ListsSide ListsVictim => new(VictimOrg, VictimProject, "rtl-victim");

    /// <summary>The rows the list, search and cursor probes need, seeded before the victim snapshot.</summary>
    protected virtual async Task SeedListsAsync(CancellationToken cancellationToken)
    {
        await using var db = await OpenSuperuserAsync().ConfigureAwait(false);
        foreach (var side in (ListsSide[])[ListsHome, ListsSibling, ListsVictim])
        {
            await SeedListRunsAsync(db, side, cancellationToken).ConfigureAwait(false);
            await SeedListConfigAsync(db, side, cancellationToken).ConfigureAwait(false);
            await SeedListAuthoringAsync(db, side, cancellationToken).ConfigureAwait(false);
            await SeedListFilterTargetsAsync(db, side, cancellationToken).ConfigureAwait(false);
        }

        foreach (var side in (ListsSide[])[ListsHome, ListsVictim])
        {
            await SeedListOrgRowsAsync(db, side, cancellationToken).ConfigureAwait(false);
        }
    }
}

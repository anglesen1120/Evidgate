using System.Globalization;

namespace Tenancy.IntegrationTests;

public sealed partial class PostgresTenancyFixture
{
    private readonly string _operatorAuthPassword =
        "operator-auth-" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);

    // The staff session store and the operator commands that run on its connection need this login; the role is
    // created without one, so the bootstrap owns the credential.
    private string OperatorAuthLoginStatement =>
        $"alter role evidgate_operator_auth login password '{_operatorAuthPassword}'";

    /// <summary>The staff-session login: the only role that may execute the operator definers.</summary>
    public string OperatorAuthConnectionString(string database) =>
        Build("evidgate_operator_auth", _operatorAuthPassword, database);
}

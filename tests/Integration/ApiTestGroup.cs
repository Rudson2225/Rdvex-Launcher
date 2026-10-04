namespace RedeNerd.IntegrationTests;

/// <summary>
/// One API host and one database, shared by every integration test class.
///
/// The sharing is not an optimisation. Each host boot applies the migrations, so
/// two classes booting their own host race each other to create the same index and
/// one of them dies with "relation already exists" — a failure that says nothing
/// about the code under test. It is also faster: one migration pass instead of one
/// per class.
///
/// Putting them in a single collection serialises the classes, which is also
/// required for correctness — the tests share one database and truncate it between
/// cases.
/// </summary>
[CollectionDefinition(Name)]
public sealed class ApiTestGroup : ICollectionFixture<AuthApiFixture>
{
    public const string Name = "api";
}

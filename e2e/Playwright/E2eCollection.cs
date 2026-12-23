using E2E.Environments;
using Xunit;

namespace E2E.Playwright;

/// <summary>
/// One collection for every e2e test class so environments never overlap: the classes run
/// sequentially and the browser is launched once for the whole run.
/// </summary>
/// <remarks>
/// A scenario's environment is a class fixture, so its classes bring it up once between them - except
/// the basic scenario's, which is a collection fixture here: nine demo stacks plus a dashboard cost real
/// time to bring up and tear down, and a dozen test classes talk to that same dashboard, so the run
/// brings it up once for all of them. Every class that shares it puts its settings file back afterwards
/// (see <see cref="E2E.Tests.Basic.ScenarioStateGuard"/>) - one environment for the whole run is only
/// safe while no test leaves it changed for the next one.
/// </remarks>
[CollectionDefinition(nameof(E2eCollectionFixture), DisableParallelization = true)]
public sealed class E2eCollectionFixture : ICollectionFixture<BrowserFixture>, ICollectionFixture<BasicEnvironment>
{
}

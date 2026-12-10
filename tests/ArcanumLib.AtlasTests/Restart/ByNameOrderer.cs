using Xunit.Abstractions;
using Xunit.Sdk;

namespace ArcanumLib.AtlasTests.Restart;

/// <summary>Runs the scenarios of a restart class in ordinal order of their method names: the arrange scenario (A_…)
/// before the one flagged RestartWorld (B_…). xUnit's default order is by a hash.</summary>
public sealed class ByNameOrderer : ITestCaseOrderer
{
    public const string Name = "ArcanumLib.AtlasTests.Restart.ByNameOrderer";

    public IEnumerable<TTestCase> OrderTestCases<TTestCase>(IEnumerable<TTestCase> testCases) where TTestCase : ITestCase
        => testCases.OrderBy(t => t.TestMethod.Method.Name, StringComparer.Ordinal).ToList();
}

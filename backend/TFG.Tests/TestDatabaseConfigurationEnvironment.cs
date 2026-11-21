namespace TFG.Tests;

internal sealed class TestDatabaseConfigurationEnvironment : IDisposable
{
    private static readonly object Sync = new();
    private static readonly IReadOnlyDictionary<string, string> TestValues =
        new Dictionary<string, string>
        {
            ["Database__Host"] = "test.invalid",
            ["Database__Port"] = "5432",
            ["Database__Name"] = "test-only-database",
            ["Database__Username"] = "tfg_runtime",
            ["Database__Password"] = "integration-test-only"
        };

    private static Dictionary<string, string?>? _previousValues;
    private static int _leaseCount;
    private bool _disposed;

    private TestDatabaseConfigurationEnvironment()
    {
    }

    public static TestDatabaseConfigurationEnvironment Acquire()
    {
        lock (Sync)
        {
            if (_leaseCount == 0)
            {
                _previousValues = TestValues.Keys.ToDictionary(
                    key => key,
                    Environment.GetEnvironmentVariable);

                foreach (var pair in TestValues)
                    Environment.SetEnvironmentVariable(pair.Key, pair.Value);
            }

            _leaseCount++;
            return new TestDatabaseConfigurationEnvironment();
        }
    }

    public void Dispose()
    {
        lock (Sync)
        {
            if (_disposed)
                return;

            _disposed = true;
            _leaseCount--;
            if (_leaseCount != 0)
                return;

            foreach (var pair in _previousValues!)
                Environment.SetEnvironmentVariable(pair.Key, pair.Value);

            _previousValues = null;
        }
    }
}

using DotKernel.AcpiSubsystem.Aml;
using DotKernel.Tests.Host.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Host;

/// <summary>
/// The interpreter (#62) on tables from real machines. Opt-in: <c>DK_AML_TABLES</c> names a directory of tables as
/// <c>acpidump -b</c> or <c>/sys/firmware/acpi/tables</c> has them, each a definition block. They are not in the
/// repository, being other people's code.
/// </summary>
public sealed class AmlTableFileTests
{
    private const string DirectoryVariable = "DK_AML_TABLES";

    [Fact]
    public void RealTablesLoadWithoutErrors()
    {
        var directory = Environment.GetEnvironmentVariable(DirectoryVariable);
        Assert.SkipWhen(string.IsNullOrEmpty(directory), $"{DirectoryVariable} is not set");
        var host = new AmlTestHost();
        var interpreter = new AmlInterpreter(host);
        var tables = Directory.GetFiles(directory!).Select(File.ReadAllBytes).Where(AmlTables.IsValid).ToList();
        // The DSDT first.
        foreach (var table in tables.OrderBy(table => AmlTables.Text(table, 0, 4) == "DSDT" ? 0 : 1))
        {
            var loaded = interpreter.Load(table);
            Assert.True(loaded.Error == AmlError.None, $"{loaded.Error} {loaded.Where}");
        }

        Assert.NotEqual(0, interpreter.TableCount);
        Assert.Empty(host.Problems);
        var devices = interpreter.Initialize();
        TestContext.Current.SendDiagnosticMessage($"{tables.Count} tables, {devices} devices");
        // Without the machine's hardware some methods fail, but only at a region.
        Assert.DoesNotContain(host.Problems, problem => problem.Error is not (AmlError.NoHandler or AmlError.Refused));
        Assert.NotEqual(0, devices);
    }
}

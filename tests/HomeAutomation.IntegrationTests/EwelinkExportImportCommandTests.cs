using HomeAutomation.Api;

namespace HomeAutomation.IntegrationTests;

/// <summary>Arguments of <c>--import-ewelink-export</c> (prompt 0094); nothing is read or written here.</summary>
public sealed class EwelinkExportImportCommandTests
{
    [Fact]
    public void ParsesTheCommandWithAnOptionalDryRun()
    {
        var options = EwelinkExportImportCommand.Parse(
            ["--import-ewelink-export=data/ewelink-exports/2026-12-31-inverter-in.xlsx", "--device=42", "--exported-on=2026-12-31", "--dry-run"])!;
        Assert.Equal(("data/ewelink-exports/2026-12-31-inverter-in.xlsx", 42L, new DateOnly(2026, 12, 31), true),
            (options.Path, options.Device, options.ExportedOn, options.DryRun));
        Assert.False(EwelinkExportImportCommand.Parse(["--import-ewelink-export=a.xlsx", "--device=1", "--exported-on=2026-12-31"])!.DryRun);
        Assert.Null(EwelinkExportImportCommand.Parse(["--migrate"]));
        // --dry-run alone with this command is not taken as a provider import.
        Assert.Null(ProviderConfigurationStartup.ParseImport(["--import-ewelink-export=a.xlsx", "--device=1", "--exported-on=2026-12-31", "--dry-run"]));
    }

    [Theory]
    [InlineData("--device=1")]
    [InlineData("--import-ewelink-export=a.xlsx", "--device=1")]
    [InlineData("--import-ewelink-export=a.xlsx", "--exported-on=2026-12-31")]
    [InlineData("--import-ewelink-export=", "--device=1", "--exported-on=2026-12-31")]
    [InlineData("--import-ewelink-export=a.xlsx", "--device=0", "--exported-on=2026-12-31")]
    [InlineData("--import-ewelink-export=a.xlsx", "--device=x", "--exported-on=2026-12-31")]
    [InlineData("--import-ewelink-export=a.xlsx", "--device=1", "--exported-on=31.12.2026")]
    [InlineData("--import-ewelink-export=a.xlsx", "--import-ewelink-export=b.xlsx", "--device=1", "--exported-on=2026-12-31")]
    public void RefusesIncompleteOrInvalidArguments(params string[] args) =>
        Assert.Throws<EwelinkExportImportArgumentException>(() => EwelinkExportImportCommand.Parse(args));
}

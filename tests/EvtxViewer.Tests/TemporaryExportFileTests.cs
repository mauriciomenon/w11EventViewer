using System.IO;
using EvtxViewer.Services;
using Xunit;

namespace EvtxViewer.Tests;

public sealed class TemporaryExportFileTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(), "w11EventViewer-tests-" + Guid.NewGuid().ToString("N"));
    private readonly string _destination;

    public TemporaryExportFileTests()
    {
        Directory.CreateDirectory(_directory);
        _destination = Path.Combine(_directory, "export.csv");
        File.WriteAllText(_destination, "antigo");
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void Publish_ReplacesTheDestinationAndLeavesNoTemporaryFile()
    {
        using (var output = new TemporaryExportFile(_destination))
        {
            File.WriteAllText(output.Path, "novo");
            output.Publish();
        }

        Assert.Equal("novo", File.ReadAllText(_destination));
        Assert.Equal([_destination], Directory.GetFiles(_directory));
    }

    [Fact]
    public void Dispose_WithoutPublish_KeepsTheDestinationAndRemovesTheTemporaryFile()
    {
        using (var output = new TemporaryExportFile(_destination))
            File.WriteAllText(output.Path, "pela metade");

        Assert.Equal("antigo", File.ReadAllText(_destination));
        Assert.Equal([_destination], Directory.GetFiles(_directory));
    }
}

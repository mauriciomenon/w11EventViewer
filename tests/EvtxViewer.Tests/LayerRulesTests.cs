using System.IO;
using System.Text.RegularExpressions;
using Xunit;

namespace EvtxViewer.Tests;

/// <summary>
/// As pastas de src/EvtxViewer sao camadas: Views -> ViewModels -> Services -> Storage -> Core ->
/// Models. Uma camada nao importa a que esta acima dela, e so Views e ViewModels usam WPF.
/// O teste le os fontes, porque tudo compila num assembly so e o compilador nao barra isso.
/// </summary>
public sealed class LayerRulesTests
{
    private const string SolutionFile = "w11EventViewer.sln";
    private const string RootNamespace = "EvtxViewer.";
    private const string Wpf = "System.Windows";

    public static TheoryData<string, string[]> Rules() => new()
    {
        { "Models", ["EvtxViewer.Core", "EvtxViewer.Storage", "EvtxViewer.Services", "EvtxViewer.ViewModels", "EvtxViewer.Views", Wpf] },
        { "Core", ["EvtxViewer.Storage", "EvtxViewer.Services", "EvtxViewer.ViewModels", "EvtxViewer.Views", Wpf] },
        { "Storage", ["EvtxViewer.Services", "EvtxViewer.ViewModels", "EvtxViewer.Views", Wpf] },
        { "Services", ["EvtxViewer.ViewModels", "EvtxViewer.Views", Wpf] },
        { "ViewModels", ["EvtxViewer.Views"] },
    };

    [Theory]
    [MemberData(nameof(Rules))]
    public void Layer_DoesNotReferenceALayerAboveIt(string layer, string[] forbidden)
    {
        var directory = Path.Combine(FindRepositoryRoot(), "src", "EvtxViewer", layer);
        var files = Directory.GetFiles(directory, "*.cs", SearchOption.AllDirectories);
        Assert.NotEmpty(files);

        var violations =
            from file in files
            from line in File.ReadLines(file)
            where !line.TrimStart().StartsWith("//", StringComparison.Ordinal)
            // Para o compilador "@Services" e o mesmo identificador que "Services".
            let code = line.Replace("@", string.Empty, StringComparison.Ordinal)
            from name in forbidden
            where code.Contains(name + ".", StringComparison.Ordinal)
                || code.Contains(name + ";", StringComparison.Ordinal)
                || IsRelativeReference(code, name)
            select $"{Path.GetFileName(file)}: {line.Trim()}";

        Assert.Empty(violations);
    }

    /// <summary>
    /// Dentro de <c>namespace EvtxViewer.Storage</c>, <c>Services.Tipo</c> compila como
    /// <c>EvtxViewer.Services.Tipo</c>, e <c>using Services;</c> ou <c>using S = Services;</c>
    /// importam a camada: o nome curto tambem conta.
    /// </summary>
    private static bool IsRelativeReference(string line, string name)
    {
        if (!name.StartsWith(RootNamespace, StringComparison.Ordinal))
            return false;

        var layer = Regex.Escape(name[RootNamespace.Length..]);
        return Regex.IsMatch(line, $@"(?<![\w.]){layer}\.[A-Z]")
            || Regex.IsMatch(line, $@"^\s*(global\s+)?using\s+(static\s+)?(\w+\s*=\s*)?{layer}\s*;");
    }

    private static string FindRepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory);
             directory is not null;
             directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, SolutionFile)))
                return directory.FullName;
        }

        throw new InvalidOperationException(
            $"{SolutionFile} nao encontrado acima de {AppContext.BaseDirectory}.");
    }
}

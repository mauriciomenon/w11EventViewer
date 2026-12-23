using System.IO;

namespace EvtxViewer;

/// <summary>Nome do produto e caminhos derivados dele. Fonte unica para titulo, pasta de dados e executavel.</summary>
internal static class AppIdentity
{
    public const string Name = "w11EventViewer";
    public const string RepositoryUrl = "https://gitlab.com/mauricio.menon/w11EventViewer";

    /// <summary>Pasta de dados do usuario: cache SQLite e log de erros.</summary>
    public static string DataDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        Name);

    /// <summary>Executavel gerado ao lado do assembly (apphost ou single-file).</summary>
    public static string AppHostPath => Path.Combine(AppContext.BaseDirectory, Name + ".exe");

    /// <summary>
    /// Executavel para abrir outra instancia. O apphost vem primeiro porque o processo
    /// atual pode ser o host generico do .NET.
    /// </summary>
    public static string? FindExecutable() =>
        File.Exists(AppHostPath) ? AppHostPath : Environment.ProcessPath;
}

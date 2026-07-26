using EvtxViewer.Core;

namespace EvtxViewer.ViewModels;

/// <summary>Cria a configuracao estatica da arvore de logs e filtros predefinidos.</summary>
internal static class LogTreeFactory
{
    public static IReadOnlyList<LogNode> Create()
    {
        static LogNode Group(string name, bool expanded = false) =>
            new(name, isGroup: true) { IsExpanded = expanded };
        static LogNode GroupWithKey(string name, string systemKey, bool expanded = false) =>
            new(name, isGroup: true, systemKey: systemKey) { IsExpanded = expanded };

        var windowsLogs = Group("Logs do Windows", expanded: true);
        windowsLogs.Children.Add(new LogNode("Aplicativo", channelName: "Application", systemKey: "windows-application"));
        windowsLogs.Children.Add(new LogNode("Seguranca", channelName: "Security", systemKey: "windows-security"));
        windowsLogs.Children.Add(new LogNode("Instalacao", channelName: "Setup", systemKey: "windows-setup"));
        windowsLogs.Children.Add(new LogNode("Sistema", channelName: "System", systemKey: "windows-system"));
        windowsLogs.Children.Add(new LogNode("Eventos Encaminhados", channelName: "ForwardedEvents", systemKey: "windows-forwarded-events"));

        var roots = new List<LogNode> { windowsLogs };
        foreach (var family in AnalysisProfileCatalog.GetNavigationFamilies())
        {
            var group = GroupWithKey(family.DisplayName, family.Id);
            foreach (var rule in AnalysisProfileCatalog.Rules.Where(rule =>
                         rule.FamilyId == family.Id && rule.ShowInNavigation))
            {
                var preset = AnalysisProfileCatalog.GetSelection(rule.Id)!;
                group.Children.Add(new LogNode(
                    rule.DisplayName,
                    preset,
                    rule.ChannelName,
                    rule.EventIds.Count == 0 ? null : string.Join(',', rule.EventIds.Order()),
                    rule.Description,
                    rule.Id));
            }
            roots.Add(group);
        }

        roots.Add(new LogNode("Protecao detectada", isGroup: true, systemKey: "detected-protection"));
        roots.Add(new LogNode(
            "Logs de Aplicativos e Servicos",
            isGroup: true,
            isDynamic: true,
            systemKey: "application-service-logs"));

        return roots;
    }
}

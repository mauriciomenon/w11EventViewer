using System.Collections.Frozen;

namespace EvtxViewer.Core;

internal static class AnalysisProfileCatalog
{
    private static readonly IReadOnlyList<string> NoText = Array.Empty<string>();
    private static readonly IReadOnlyList<string> LicenseTerms = Text("license", "licenca", "activation", "ativacao");
    private static readonly IReadOnlyList<string> DefinitionTerms = Text("definition", "definitions", "signature", "assinatura", "vaccine", "vaccines", "vacina", "vacinas");
    private static readonly IReadOnlyList<string> UpdateTerms = Text("update", "updated", "atualizacao", "atualizado");
    private static readonly IReadOnlyList<string> LoadTerms = Text("load", "loaded", "carregado", "carregamento");
    private static readonly IReadOnlyList<string> ScanTerms = Text("scan", "scanning", "verificacao", "varredura");
    private static readonly IReadOnlyList<string> DetectionTerms = Text("detection", "detected", "deteccao", "ameaca");
    private static readonly IReadOnlyList<string> QuarantineTerms = Text("quarantine", "quarantined", "quarentena");
    private static readonly IReadOnlyList<string> SupportTerms = Text("support", "supportability", "suporte");
    private static readonly IReadOnlyList<string> HealthTerms = Text("health", "healthy", "saude", "integridade");

    public static IReadOnlyList<AnalysisFamilyProfile> Families { get; } = ReadOnly<AnalysisFamilyProfile>(
    [
        new("security", "Filtros de Seguranca", 10, true),
        new("system", "Filtros de Sistema", 20, true),
        new("disk", "Filtros de Hardware e Disco", 30, true),
        new("power", "Filtros de Energia", 40, true),
        new("network", "Filtros de Rede", 50, true),
        new("windows-update", "Filtros de Windows Update", 60, true),
        new("application", "Filtros de Aplicativo", 70, true),
        new("software", "Filtros de Software e Instalacao", 80, true),
        new("antivirus", "Filtros Windows Defender e Antivirus", 90, true),
        new("firewall", "Filtros de Firewall Windows", 100, true),
        new("gpo", "Filtros de Politicas de Grupo", 110, true),
        new("performance", "Filtros de Desempenho e Recursos", 120, true),
        new("services", "Filtros de Servicos e Drivers", 130, true),
        new("licensing", "Filtros de Ativacao e Licenca", 140, true)
    ]);

    public static IReadOnlyList<AnalysisProductProfile> Products { get; } = ReadOnly<AnalysisProductProfile>(
    [
        Product("microsoft-defender", "Microsoft Defender", "Microsoft Defender"),
        Product("microsoft-antimalware", "Microsoft Antimalware", "Microsoft Antimalware", "Microsoft Security Essentials", "Forefront Endpoint Protection", "System Center Endpoint Protection"),
        Product("symantec", "Symantec", "Symantec", "Norton"),
        Product("mcafee", "McAfee", "McAfee", "Trellix"),
        Product("avg", "AVG", "AVG"),
        Product("avast", "Avast", "Avast"),
        Product("kaspersky", "Kaspersky", "Kaspersky"),
        Product("eset", "ESET", "ESET"),
        Product("bitdefender", "Bitdefender", "Bitdefender"),
        Product("sophos", "Sophos", "Sophos"),
        Product("trend-micro", "Trend Micro", "Trend Micro"),
        Product("f-secure", "F-Secure", "F-Secure"),
        Product("panda", "Panda", "Panda"),
        Product("malwarebytes", "Malwarebytes", "Malwarebytes"),
        Product("webroot", "Webroot", "Webroot"),
        Product("crowdstrike", "CrowdStrike", "CrowdStrike"),
        Product("sentinelone", "SentinelOne", "SentinelOne")
    ]);

    public static IReadOnlyList<AnalysisEventRule> Rules { get; } = ReadOnly(BuildRules().ToArray());

    static AnalysisProfileCatalog() => Validate();

    public static IReadOnlyList<AnalysisFamilyProfile> GetNavigationFamilies() =>
        ReadOnly(Families.Where(family => family.AlwaysVisible || Rules.Any(rule =>
                rule.FamilyId == family.Id && rule.ShowInNavigation))
            .OrderBy(family => family.Order)
            .ToArray());

    public static AnalysisProductProfile? MatchProduct(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return null;

        return Products.FirstOrDefault(product => product.NameAliases.Any(alias =>
            MatchesIdentity(name, alias)));
    }

    public static bool MatchesIdentity(string name, string alias)
    {
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(alias))
            return false;

        var candidate = name.Trim();
        var phrase = alias.Trim();
        for (var start = 0; start <= candidate.Length - phrase.Length;)
        {
            var index = candidate.IndexOf(
                phrase,
                start,
                StringComparison.OrdinalIgnoreCase);
            if (index < 0)
                return false;

            var end = index + phrase.Length;
            if ((index == 0 || !char.IsLetterOrDigit(candidate[index - 1]))
                && (end == candidate.Length || !char.IsLetterOrDigit(candidate[end])))
            {
                return true;
            }
            start = index + 1;
        }
        return false;
    }

    public static AnalysisPresetSelection? GetSelection(string ruleId)
    {
        var rule = Rules.FirstOrDefault(candidate => candidate.Id == ruleId);
        return rule is null ? null : new AnalysisPresetSelection(
            rule.Id, rule.DisplayName, ReadOnly([rule]));
    }

    public static void Validate()
    {
        ValidateIds(Families.Select(family => family.Id), "family");
        ValidateIds(Products.Select(product => product.Id), "product");
        ValidateIds(Rules.Select(rule => rule.Id), "rule");

        var families = Families.Select(family => family.Id).ToHashSet(StringComparer.Ordinal);
        var products = Products.Select(product => product.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var rule in Rules)
        {
            if (!families.Contains(rule.FamilyId))
                throw Invalid("unknown family", rule.Id);
            if (rule.ProductId is not null && !products.Contains(rule.ProductId))
                throw Invalid("unknown product", rule.Id);
            if (rule.ProductId is not null && string.IsNullOrWhiteSpace(rule.ChannelName)
                && rule.ProviderAliases.Count == 0)
                throw Invalid("product rule without channel or provider", rule.Id);
            if (rule.Confidence == AnalysisConfidence.Exact && rule.EventIds.Count == 0)
                throw Invalid("exact rule without event IDs", rule.Id);
            if (rule.Confidence == AnalysisConfidence.Textual && rule.MessageTerms.Count == 0)
                throw Invalid("textual rule without message terms", rule.Id);
            if (rule.MessageTerms.Any(string.IsNullOrWhiteSpace))
                throw Invalid("empty message term", rule.Id);
            if (GetSelection(rule.Id) is { Rules.Count: > 64 })
                throw Invalid("selection with more than 64 rules", rule.Id);
        }
    }

    private static IReadOnlyList<AnalysisEventRule> BuildRules()
    {
        var rules = new List<AnalysisEventRule>
        {
            Exact("security-logons", "security", "logons", "Logons e autenticacoes", "Logons e autenticacoes", "Security", [4624, 4625, 4634, 4647, 4648, 4672, 4778, 4779], "Sucesso/falha de logon, logoff, logon remoto (RDP), logon com privilegios especiais."),
            Exact("security-permissions", "security", "permissions", "Mudancas de permissao de usuarios e grupos", "Mudancas de permissao de usuarios e grupos", "Security", [4670, 4715, 4716, 4720, 4722, 4724, 4726, 4728, 4730, 4732, 4734, 4738, 4740, 4767, 4780, 4794], "Permissoes alteradas, contas criadas/habilitadas/desativadas/excluidas, mudancas em grupos."),
            Exact("security-processes", "security", "processes", "Criacao e termino de processos", "Criacao e termino de processos", "Security", [4688, 4689], "Auditoria de processo iniciado e finalizado (requer audit policy de Process Creation)."),
            Exact("security-files", "security", "files", "Acesso a arquivos e pastas", "Acesso a arquivos e pastas", "Security", [4656, 4658, 4660, 4663], "Tentativas de abrir/ler/gravar/excluir objetos (requer SACL configurada no objeto)."),
            Exact("security-shares", "security", "shares", "Compartilhamento de rede", "Compartilhamento de rede", "Security", [5140, 5142, 5143, 5144, 5145], "Criacao/alteracao/exclusao de compartilhamentos e acessos a arquivos via rede."),
            Exact("security-policies", "security", "policies", "Politicas e direitos de conta", "Politicas e direitos de conta", "Security", [4703, 4704, 4713, 4717, 4718, 4719, 4826], "Mudancas em direitos de usuario, politicas de auditoria e politica de seguranca."),
            Exact("system-services", "system", "services", "Falhas de servicos e drivers", "Falhas de servicos e drivers", "System", [7000, 7001, 7002, 7009, 7022, 7023, 7024, 7026, 7031, 7034, 7036, 7041], "Servicos que falharam ao iniciar, pararam inesperadamente ou travaram."),
            Exact("system-kernel", "system", "kernel", "Erros criticos de kernel", "Erros criticos de kernel", "System", [41, 1001, 6008], "Reinicios inesperados (BugCheck), Kernel-Power, desligamentos sujos."),
            Exact("system-uptime", "system", "uptime", "Tempo de atividade do sistema", "Tempo de atividade do sistema", "System", [6005, 6006, 6008, 6013], "Eventos de inicio/fim de evento (log), estimativa de uptime."),
            Exact("disk-errors", "disk", "errors", "Erros de disco e bad blocks", "Erros de disco e bad blocks", "System", [7, 11, 9, 15, 51, 52, 153, 129, 1001], "Erros de leitura/gravacao, bad blocks, timeouts de disco (disk, Ntfs, disk Controller)."),
            Exact("disk-pnp", "disk", "pnp", "Eventos de Plug and Play", "Eventos de Plug and Play", "System", [20001, 20002, 20003, 20010, 20011, 20012, 20013, 20014, 20015], "Deteccao/instalacao/remocao de dispositivos PnP."),
            Exact("power-restarts", "power", "restarts", "Reinicios e quedas de energia", "Reinicios e quedas de energia", "System", [41, 6008, 1001], "Kernel-Power 41 (reinicio inesperado), BugCheck, desligamento sujo."),
            Exact("power-sleep", "power", "sleep", "Suspensao, hibernacao e bateria", "Suspensao, hibernacao e bateria", "System", [42, 107, 109, 131, 506, 507], "Entrada/saida de suspensao, hibernacao, eventos de bateria."),
            Exact("network-wifi", "network", "wifi", "Wi-Fi e adaptadores sem fio", "Wi-Fi e adaptadores sem fio", "System", [4000, 4001, 4002, 4200, 4201, 4202, 4203], "Conexao/desconexao de WLAN, troca de rede, quedas de Wi-Fi."),
            Exact("network-dhcp", "network", "dhcp", "DHCP e configuracao de IP", "DHCP e configuracao de IP", "System", [1001, 1002, 1003, 1010, 1014, 50104], "Obtencao/renovacao/erro de DHCP, conflitos de IP, falhas DNS (1014)."),
            Exact("network-time", "network", "time", "Time (NTP) e sincronizacao de relogio", "Time (NTP) e sincronizacao de relogio", "System", [142, 143, 144, 145, 146, 52, 53], "Sincronizacao com servidor de hora, mudancas de horario/verao."),
            ExactProvider("windows-update-installed", "windows-update", "installed", "Atualizacoes instaladas com sucesso", "Atualizacoes instaladas com sucesso", "System", "Microsoft-Windows-WindowsUpdateClient", [19], "Confirma uma instalacao registrada pelo Windows Update Client. Nao representa apenas busca ou download."),
            ExactProvider("windows-update-install-started", "windows-update", "install-started", "Instalacao iniciada", "Instalacao iniciada", "System", "Microsoft-Windows-WindowsUpdateClient", [43], "Instalacao de atualizacao iniciada pelo Windows Update Client."),
            ExactProvider("windows-update-install-failed", "windows-update", "install-failed", "Falha de instalacao", "Falha de instalacao", "System", "Microsoft-Windows-WindowsUpdateClient", [20], "Falha de instalacao registrada pelo Windows Update Client."),
            ExactProvider("windows-update-restart-required", "windows-update", "restart-required", "Reinicio necessario", "Reinicio necessario", "System", "Microsoft-Windows-WindowsUpdateClient", [21], "Atualizacao instalada que requer reinicio."),
            Exact("windows-update-search-download", "windows-update", "search-download", "Busca e download", "Busca e download de atualizacoes", "Setup", [1, 2, 3], "Busca e download de atualizacoes no canal Setup. Nao confirma instalacao."),
            Exact("application-crashes", "application", "crashes", "Travamentos e excecoes (.NET, etc)", "Travamentos e excecoes (.NET, etc)", "Application", [1000, 1001, 1002, 1023, 1026], "Aplicativos que pararam de funcionar, CLR exceptions, AppCrash."),
            Exact("application-services", "application", "services", "Erros comuns de servicos de app", "Erros comuns de servicos de app", "Application", [3000, 3001, 3002, 3003, 3004, 3005, 3333, 3334], "Erros genericos reportados por aplicativos no log Application."),
            ExactProvider("software-msi-installed", "software", "installed", "Instalacao concluida", "Instalacao concluida", "Application", "MsiInstaller", [11707], "MsiInstaller: instalacao concluida."),
            ExactProvider("software-msi-install-failed", "software", "install-failed", "Falha de instalacao", "Falha de instalacao", "Application", "MsiInstaller", [11708], "MsiInstaller: falha de instalacao."),
            ExactProvider("software-msi-removed", "software", "removed", "Remocao", "Remocao", "Application", "MsiInstaller", [11724], "MsiInstaller: remocao concluida."),
            ExactProvider("software-msi-repair", "software", "repair", "Reparacao ou reinstalacao concluida", "Reparacao ou reinstalacao concluida", "Application", "MsiInstaller", [1035], "MsiInstaller: reparacao ou reinstalacao concluida."),
            Exact("software-tasks", "software", "tasks", "Tarefas agendadas (Task Scheduler)", "Tarefas agendadas (Task Scheduler)", "System", [100, 102, 103, 107, 108, 129, 130, 200, 201, 202, 329], "Tarefas agendadas iniciadas/concluidas/falhadas pelo agendador de tarefas."),
            ProductUncatalogued("antivirus-legacy-detection", "antivirus", "detection", "Deteccao de ameacas e malware", "Deteccao de ameacas e malware", "microsoft-defender", "Application", "Microsoft-Windows-Windows Defender", [1116, 1117, 1118, 1119, 1150, 1151, 2000, 2001], "Microsoft-Windows-Windows Defender: malware detectado, removido, alteracoes de estado."),
            ProductUncatalogued("antivirus-legacy-definitions", "antivirus", "definitions", "Assinaturas e definicoes (vacinas)", "Assinaturas e definicoes do Defender", "microsoft-defender", "Application", "Microsoft-Windows-Windows Defender", [2000, 2001, 2002, 2003, 2004, 2005], "Sucesso/falha de atualizacao das assinaturas de virus do Defender."),
            Exact("gpo-application", "gpo", "application", "Aplicacao de politicas (GPO)", "Aplicacao de politicas (GPO)", "System", [1500, 1501, 1502, 1503, 4112, 5312, 5313, 7016], "Sucesso/falha no processamento de GPOs de computador e usuario (Group Policy)."),
            Exact("gpo-logon", "gpo", "logon", "Mapeamento de unidades e scripts de logon", "Mapeamento de unidades e scripts de logon", "System", [8192, 8193, 8194, 4099, 4112], "Scripts de logon, mapeamentos de rede aplicados via GPO."),
            Exact("performance-memory", "performance", "memory", "Esgotamento de memoria (Resource Exhaustion)", "Esgotamento de memoria (Resource Exhaustion)", "System", [2004, 2005, 2000, 2001, 2002, 2003], "Diagnosis-Performance: memoria quase esgotada, commit limit atingido."),
            Exact("performance-boot", "performance", "boot", "Lentidao de inicializacao e desligamento", "Lentidao de inicializacao e desligamento", "System", [100, 101, 102, 103, 109, 200, 201, 202], "Eventos de boot/shutdown lentos (Diagnosis-Performance / Kernel-Boot)."),
            Exact("services-crash", "services", "crash", "Servicos parados/crash", "Servicos parados/crash", "System", [7031, 7032, 7034, 7036, 7040, 7041, 7045], "Service Control Manager: servicos que pararam, travaram, foram alterados ou novos."),
            Exact("services-drivers", "services", "drivers", "Falhas de driver e PnP", "Falhas de driver e PnP", "System", [7000, 7001, 7002, 7009, 7022, 7023, 7024, 7026, 20001, 20002], "Servicos/drivers que falharam ao iniciar, eventos de Plug and Play."),
            Exact("licensing-windows", "licensing", "activation", "Estado de ativacao do Windows", "Estado de ativacao do Windows", "Application", [8192, 8193, 8194, 8195, 8196, 8197, 8198, 8199], "LicenseActivation/Spp: ativacao, KMS, status de licenca do Windows/Office."),
            ProductExact("defender-scan", "antivirus", "scan", "Verificacoes", "Verificacoes do Defender", "microsoft-defender", "Microsoft-Windows-Windows Defender/Operational", "Microsoft-Windows-Windows Defender", [1000, 1001, 1002, 2030, 2031]),
            ProductExact("defender-detection", "antivirus", "detection", "Deteccao", "Deteccao do Defender", "microsoft-defender", "Microsoft-Windows-Windows Defender/Operational", "Microsoft-Windows-Windows Defender", [1006, 1007, 1008, 1009, 1010, 1011, 1012, 1013, 1014, 1015, 1116, 1117, 1118, 1119]),
            ProductExact("defender-definitions", "antivirus", "definitions", "Assinaturas e definicoes (vacinas)", "Assinaturas e definicoes do Defender", "microsoft-defender", "Microsoft-Windows-Windows Defender/Operational", "Microsoft-Windows-Windows Defender", [2000, 2001, 2004, 2010, 2011, 2012, 2013]),
            ProductExact("defender-platform", "antivirus", "platform", "Plataforma", "Plataforma do Defender", "microsoft-defender", "Microsoft-Windows-Windows Defender/Operational", "Microsoft-Windows-Windows Defender", [2002, 2003, 2004, 2005, 2006, 2007]),
            ProductExact("defender-cloud", "antivirus", "cloud", "Cloud", "Cloud do Defender", "microsoft-defender", "Microsoft-Windows-Windows Defender/Operational", "Microsoft-Windows-Windows Defender", [2020, 2021, 2050]),
            ProductExact("defender-support", "antivirus", "support", "Suporte", "Suporte do Defender", "microsoft-defender", "Microsoft-Windows-Windows Defender/Operational", "Microsoft-Windows-Windows Defender", [2040, 2041, 2042]),
            ProductExact("defender-health", "antivirus", "health", "Saude", "Saude do Defender", "microsoft-defender", "Microsoft-Windows-Windows Defender/Operational", "Microsoft-Windows-Windows Defender", [1150, 1151, 3002, 3007, 5000, 5001, 5004, 5007, 5008, 5009, 5010, 5011, 5012, 5013]),
            ProductExact("defender-expiration", "antivirus", "expiration", "Expiracao", "Expiracao do Defender", "microsoft-defender", "Microsoft-Windows-Windows Defender/Operational", "Microsoft-Windows-Windows Defender", [5100, 5101]),
            ProductExact("antimalware-detection", "antivirus", "detection", "Deteccao", "Deteccao Microsoft Antimalware", "microsoft-antimalware", "System", "Microsoft Antimalware", [1116, 1117, 1118, 1119]),
            ProductExact("symantec-definitions", "antivirus", "definitions", "Assinaturas e definicoes (vacinas)", "Assinaturas e definicoes Symantec Endpoint Protection", "symantec", "Application", ["Symantec Antivirus", "Symantec AntiVirus"], [40, 74, 80]),
            ProductExact("symantec-sonar", "antivirus", "sonar", "SONAR", "SONAR Symantec Endpoint Protection", "symantec", "Application", ["Symantec Antivirus", "Symantec AntiVirus"], [73]),
            ProductExact("firewall-blocked", "firewall", "blocked", "Bloqueados", "Firewall: conexoes bloqueadas", null, "Security", "Microsoft-Windows-Security-Auditing", [5031, 5152, 5153, 5155, 5157, 5159]),
            ProductExact("firewall-allowed", "firewall", "allowed", "Permitidos", "Firewall: conexoes permitidas", null, "Security", "Microsoft-Windows-Security-Auditing", [5154, 5156, 5158]),
            ProductExact("firewall-service", "firewall", "service", "Servico", "Firewall: servico", null, "Security", "Microsoft-Windows-Security-Auditing", [5024, 5025, 5030]),
            ProductExact("firewall-failures", "firewall", "failures", "Falhas", "Firewall: falhas", null, "Security", "Microsoft-Windows-Security-Auditing", [5027, 5028, 5029, 5032, 5033, 5034, 5035, 5037]),
            ProductExact("firewall-policy", "firewall", "policy", "Politica", "Firewall: politica", null, "Security", "Microsoft-Windows-Security-Auditing", [4944, 4945, 4946, 4947, 4948, 4949, 4950, 4951, 4952, 4953, 4954, 4956, 4957, 4958]),
            ProductExact("firewall-integration", "firewall", "integration", "Integracao", "Firewall: integracao", null, "Security", "Microsoft-Windows-Security-Auditing", [6406, 6408]),
            ProductExact("firewall-operational", "firewall", "operational", "Operacional", "Firewall: operacional", null, "Microsoft-Windows-Windows Firewall With Advanced Security/Firewall", "Microsoft-Windows-Windows Firewall With Advanced Security", [2002, 2003, 2004, 2005, 2006, 2008, 2009, 2010, 2011, 2032, 2033, 2043])
        };

        foreach (var product in Products.Where(product => product.Id is not "microsoft-defender" and not "microsoft-antimalware" and not "symantec"))
            AddTextualRules(rules, product);
        return rules;
    }

    private static void AddTextualRules(List<AnalysisEventRule> rules, AnalysisProductProfile product)
    {
        AddTextualRule(rules, product, "license", "Licenca", LicenseTerms);
        AddTextualRule(rules, product, "definitions", "Assinaturas e definicoes (vacinas)", DefinitionTerms);
        AddTextualRule(rules, product, "update", "Atualizacao", UpdateTerms);
        AddTextualRule(rules, product, "load", "Carregamento", LoadTerms);
        AddTextualRule(rules, product, "scan", "Verificacao", ScanTerms);
        AddTextualRule(rules, product, "detection", "Deteccao", DetectionTerms);
        AddTextualRule(rules, product, "quarantine", "Quarentena", QuarantineTerms);
        AddTextualRule(rules, product, "support", "Suporte", SupportTerms);
        AddTextualRule(rules, product, "health", "Saude", HealthTerms);
    }

    private static void AddTextualRule(List<AnalysisEventRule> rules, AnalysisProductProfile product, string categoryId, string categoryName, IReadOnlyList<string> terms) =>
        rules.Add(new AnalysisEventRule(
            $"{product.Id}-{categoryId}", "antivirus", categoryId, categoryName,
            $"{product.DisplayName}: {categoryName}", product.Id, string.Empty,
            product.NameAliases, Ids(), terms, AnalysisConfidence.Textual, false,
            $"Evento textual de {product.DisplayName}: {categoryName}."));

    private static AnalysisEventRule Exact(string id, string familyId, string categoryId,
        string categoryName, string displayName, string channelName, int[] eventIds, string description) =>
        new(id, familyId, categoryId, categoryName, displayName, null, channelName, NoText,
            Ids(eventIds), NoText, AnalysisConfidence.Exact, true, description);

    private static AnalysisEventRule ExactProvider(string id, string familyId, string categoryId,
        string categoryName, string displayName, string channelName, string provider,
        int[] eventIds, string description) =>
        new(id, familyId, categoryId, categoryName, displayName, null, channelName,
            Text(provider), Ids(eventIds), NoText, AnalysisConfidence.Exact, true, description);

    private static AnalysisEventRule Uncatalogued(string id, string familyId, string categoryId,
        string categoryName, string displayName, string channelName, int[] eventIds, string description) =>
        new(id, familyId, categoryId, categoryName, displayName, null, channelName, NoText,
            Ids(eventIds), NoText, AnalysisConfidence.Uncatalogued, true, description);

    private static AnalysisEventRule ProductUncatalogued(string id, string familyId, string categoryId,
        string categoryName, string displayName, string productId, string channelName, string provider,
        int[] eventIds, string description) =>
        new(id, familyId, categoryId, categoryName, displayName, productId, channelName, Text(provider),
            Ids(eventIds), NoText, AnalysisConfidence.Uncatalogued, true, description);

    private static AnalysisEventRule ProductExact(string id, string familyId, string categoryId,
        string categoryName, string displayName, string? productId, string channelName,
        string provider, int[] eventIds) =>
        ProductExact(id, familyId, categoryId, categoryName, displayName, productId, channelName,
            [provider], eventIds);

    private static AnalysisEventRule ProductExact(string id, string familyId, string categoryId,
        string categoryName, string displayName, string? productId, string channelName,
        IReadOnlyList<string> providers, int[] eventIds) =>
        new(id, familyId, categoryId, categoryName, displayName, productId, channelName,
            Text(providers.ToArray()), Ids(eventIds), NoText, AnalysisConfidence.Exact,
            productId is null,
            $"Regra exata: {displayName}.");

    private static AnalysisProductProfile Product(string id, string displayName, params string[] aliases) =>
        new(id, displayName, Text(aliases));

    private static IReadOnlyList<string> Text(params string[] values) => Array.AsReadOnly(values);
    private static IReadOnlySet<int> Ids(params int[] values) => values.ToFrozenSet();
    private static IReadOnlyList<T> ReadOnly<T>(T[] values) => Array.AsReadOnly(values);

    private static void ValidateIds(IEnumerable<string> ids, string type)
    {
        var duplicate = ids.GroupBy(id => id, StringComparer.Ordinal).FirstOrDefault(group => group.Count() > 1);
        if (duplicate is not null)
            throw new InvalidOperationException($"Analysis catalog contains duplicate {type} id: {duplicate.Key}.");
    }

    private static InvalidOperationException Invalid(string violation, string ruleId) =>
        new($"Analysis catalog has {violation}: {ruleId}.");
}

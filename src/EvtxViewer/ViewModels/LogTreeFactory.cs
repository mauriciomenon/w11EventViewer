namespace EvtxViewer.ViewModels;

/// <summary>Cria a configuracao estatica da arvore de logs e filtros predefinidos.</summary>
internal static class LogTreeFactory
{
    public static IReadOnlyList<LogNode> Create()
    {
        static LogNode Group(string name, bool isDynamic = false) =>
            new(name, isGroup: true, isDynamic: isDynamic) { IsExpanded = true };

        var roots = new List<LogNode>();

        var winLogs = Group("Logs do Windows");
        winLogs.Children.Add(new LogNode("Aplicativo", channelName: "Application"));
        winLogs.Children.Add(new LogNode("Seguranca", channelName: "Security"));
        winLogs.Children.Add(new LogNode("Instalacao", channelName: "Setup"));
        winLogs.Children.Add(new LogNode("Sistema", channelName: "System"));
        winLogs.Children.Add(new LogNode("Eventos Encaminhados", channelName: "ForwardedEvents"));
        roots.Add(winLogs);

        var security = Group("Filtros de Seguranca");
        security.Children.Add(new LogNode("Logons e autenticacoes",
            channelName: "Security", filterIds: "4624,4625,4634,4647,4648,4672,4778,4779",
            description: "Sucesso/falha de logon, logoff, logon remoto (RDP), logon com privilegios especiais."));
        security.Children.Add(new LogNode("Mudancas de permissao de usuarios e grupos",
            channelName: "Security", filterIds: "4670,4715,4716,4720,4722,4724,4726,4728,4730,4732,4734,4738,4740,4767,4780,4794",
            description: "Permissoes alteradas, contas criadas/habilitadas/desativadas/excluidas, mudancas em grupos."));
        security.Children.Add(new LogNode("Criacao e termino de processos",
            channelName: "Security", filterIds: "4688,4689",
            description: "Auditoria de processo iniciado e finalizado (requer audit policy de Process Creation)."));
        security.Children.Add(new LogNode("Acesso a arquivos e pastas",
            channelName: "Security", filterIds: "4656,4658,4660,4663",
            description: "Tentativas de abrir/ler/gravar/excluir objetos (requer SACL configurada no objeto)."));
        security.Children.Add(new LogNode("Compartilhamento de rede",
            channelName: "Security", filterIds: "5140,5142,5143,5144,5145",
            description: "Criacao/alteracao/exclusao de compartilhamentos e acessos a arquivos via rede."));
        security.Children.Add(new LogNode("Politicas e direitos de conta",
            channelName: "Security", filterIds: "4703,4704,4713,4717,4718,4719,4826",
            description: "Mudancas em direitos de usuario, politicas de auditoria e politica de seguranca."));
        roots.Add(security);

        var sysFilters = Group("Filtros de Sistema");
        sysFilters.Children.Add(new LogNode("Falhas de servicos e drivers",
            channelName: "System", filterIds: "7000,7001,7002,7009,7022,7023,7024,7026,7031,7034,7036,7041",
            description: "Servicos que falharam ao iniciar, pararam inesperadamente ou travaram."));
        sysFilters.Children.Add(new LogNode("Erros criticos de kernel",
            channelName: "System", filterIds: "41,1001,6008",
            description: "Reinicios inesperados (BugCheck), Kernel-Power, desligamentos sujos."));
        sysFilters.Children.Add(new LogNode("Tempo de atividade do sistema",
            channelName: "System", filterIds: "6005,6006,6008,6013",
            description: "Eventos de inicio/fim de evento (log), estimativa de uptime."));
        roots.Add(sysFilters);

        var hw = Group("Filtros de Hardware e Disco");
        hw.Children.Add(new LogNode("Erros de disco e bad blocks",
            channelName: "System", filterIds: "7,11,9,15,51,52,153,129,1001",
            description: "Erros de leitura/gravacao, bad blocks, timeouts de disco (disk, Ntfs, disk Controller)."));
        hw.Children.Add(new LogNode("Eventos de Plug and Play",
            channelName: "System", filterIds: "20001,20002,20003,20010,20011,20012,20013,20014,20015",
            description: "Deteccao/instalacao/remocao de dispositivos PnP."));
        roots.Add(hw);

        var power = Group("Filtros de Energia");
        power.Children.Add(new LogNode("Reinicios e quedas de energia",
            channelName: "System", filterIds: "41,6008,1001",
            description: "Kernel-Power 41 (reinicio inesperado), BugCheck, desligamento sujo."));
        power.Children.Add(new LogNode("Suspensao, hibernacao e bateria",
            channelName: "System", filterIds: "42,107,109,131,506,507",
            description: "Entrada/saida de suspensao, hibernacao, eventos de bateria."));
        roots.Add(power);

        var net = Group("Filtros de Rede");
        net.Children.Add(new LogNode("Wi-Fi e adaptadores sem fio",
            channelName: "System", filterIds: "4000,4001,4002,4200,4201,4202,4203",
            description: "Conexao/desconexao de WLAN, troca de rede, quedas de Wi-Fi."));
        net.Children.Add(new LogNode("DHCP e configuracao de IP",
            channelName: "System", filterIds: "1001,1002,1003,1010,1014,50104",
            description: "Obtencao/renovacao/erro de DHCP, conflitos de IP, falhas DNS (1014)."));
        net.Children.Add(new LogNode("Time (NTP) e sincronizacao de relogio",
            channelName: "System", filterIds: "142,143,144,145,146,52,53",
            description: "Sincronizacao com servidor de hora, mudancas de horario/verao."));
        roots.Add(net);

        var upd = Group("Filtros de Windows Update");
        upd.Children.Add(new LogNode("Busca e download de atualizacoes",
            channelName: "Setup", filterIds: "1,2,3",
            description: "Inicio/fim de busca e download de pacotes do Windows Update (canal Setup)."));
        upd.Children.Add(new LogNode("Falhas de instalacao",
            channelName: "Setup", filterIds: "3,4,5,7",
            description: "Atualizacoes que falharam ao instalar ou exigiram reboot."));
        roots.Add(upd);

        var appCrash = Group("Filtros de Aplicativo");
        appCrash.Children.Add(new LogNode("Travamentos e excecoes (.NET, etc)",
            channelName: "Application", filterIds: "1000,1001,1002,1023,1026",
            description: "Aplicativos que pararam de funcionar, CLR exceptions, AppCrash."));
        appCrash.Children.Add(new LogNode("Erros comuns de servicos de app",
            channelName: "Application", filterIds: "3000,3001,3002,3003,3004,3005,3333,3334",
            description: "Erros genericos reportados por aplicativos no log Application."));
        roots.Add(appCrash);

        var sw = Group("Filtros de Software e Instalacao");
        sw.Children.Add(new LogNode("Instalacao e remocao de pacotes MSI",
            channelName: "Application", filterIds: "1033,1034,11707,11708,11724,11725,11729,11730",
            description: "MsiInstaller: instalacoes/remocoes concluidas ou falhas de pacotes MSI."));
        sw.Children.Add(new LogNode("Tarefas agendadas (Task Scheduler)",
            channelName: "System", filterIds: "100,102,103,107,108,129,130,200,201,202,329",
            description: "Tarefas agendadas iniciadas/concluidas/falhadas pelo agendador de tarefas."));
        roots.Add(sw);

        var def = Group("Filtros de Seguranca Windows Defender");
        def.Children.Add(new LogNode("Deteccao de ameacas e malware",
            channelName: "Application", filterIds: "1116,1117,1118,1119,1150,1151,2000,2001",
            description: "Microsoft-Windows-Windows Defender: malware detectado, removido, alteracoes de estado."));
        def.Children.Add(new LogNode("Atualizacoes de assinatura",
            channelName: "Application", filterIds: "2000,2001,2002,2003,2004,2005",
            description: "Sucesso/falha de atualizacao das assinaturas de virus do Defender."));
        roots.Add(def);

        var gpo = Group("Filtros de Politicas de Grupo");
        gpo.Children.Add(new LogNode("Aplicacao de politicas (GPO)",
            channelName: "System", filterIds: "1500,1501,1502,1503,4112,5312,5313,7016",
            description: "Sucesso/falha no processamento de GPOs de computador e usuario (Group Policy)."));
        gpo.Children.Add(new LogNode("Mapeamento de unidades e scripts de logon",
            channelName: "System", filterIds: "8192,8193,8194,4099,4112",
            description: "Scripts de logon, mapeamentos de rede aplicados via GPO."));
        roots.Add(gpo);

        var perf = Group("Filtros de Desempenho e Recursos");
        perf.Children.Add(new LogNode("Esgotamento de memoria (Resource Exhaustion)",
            channelName: "System", filterIds: "2004,2005,2000,2001,2002,2003",
            description: "Diagnosis-Performance: memoria quase esgotada, commit limit atingido."));
        perf.Children.Add(new LogNode("Lentidao de inicializacao e desligamento",
            channelName: "System", filterIds: "100,101,102,103,109,200,201,202",
            description: "Eventos de boot/shutdown lentos (Diagnosis-Performance / Kernel-Boot)."));
        roots.Add(perf);

        var svc = Group("Filtros de Servicos e Drivers");
        svc.Children.Add(new LogNode("Servicos parados/crash",
            channelName: "System", filterIds: "7031,7032,7034,7036,7040,7041,7045",
            description: "Service Control Manager: servicos que pararam, travaram, foram alterados ou novos."));
        svc.Children.Add(new LogNode("Falhas de driver e PnP",
            channelName: "System", filterIds: "7000,7001,7002,7009,7022,7023,7024,7026,20001,20002",
            description: "Servicos/drivers que falharam ao iniciar, eventos de Plug and Play."));
        roots.Add(svc);

        var lic = Group("Filtros de Ativacao e Licenca");
        lic.Children.Add(new LogNode("Estado de ativacao do Windows",
            channelName: "Application", filterIds: "8192,8193,8194,8195,8196,8197,8198,8199",
            description: "LicenseActivation/Spp: ativacao, KMS, status de licenca do Windows/Office."));
        roots.Add(lic);

        roots.Add(new LogNode(
            "Logs de Aplicativos e Servicos",
            isGroup: true,
            isDynamic: true));

        return roots;
    }
}

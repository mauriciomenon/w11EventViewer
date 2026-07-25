using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using EvtxViewer.Storage;
using EvtxViewer.Core;
using EvtxViewer.Models;
using Microsoft.Win32;

namespace EvtxViewer.ViewModels;

/// <summary>
/// Orquestra carga, filtros, sorting, selecao, export e log de erros.
/// Thread-safe: toda mutacao de ObservableCollection vai para o Dispatcher.
/// </summary>
public sealed class MainViewModel : ViewModelBase
{
    /// <summary>
    /// Disparado quando uma carga falha por acesso negado (canal protegido, ex: Security).
    /// A View assina e mostra o dialogo de elevacao (UAC). Carrega o label da carga.
    /// </summary>
    public event Action<string>? AdminElevationRequested;

    private readonly EvtxReader _reader = new();
    private CancellationTokenSource? _cts;
    private readonly DispatcherTimer _searchDebounce = new()
    {
        Interval = TimeSpan.FromMilliseconds(300),
        IsEnabled = false
    };
    private readonly DispatcherTimer _idsDebounce = new()
    {
        Interval = TimeSpan.FromMilliseconds(400),
        IsEnabled = false
    };
    private CancellationTokenSource? _idsCts;
    private readonly TaskScheduler _uiScheduler = TaskScheduler.FromCurrentSynchronizationContext();
    /// <summary>Descreve a ultima carga para permitir "Atualizar".</summary>
    private LoadRequest? _lastLoad;

    /// <summary>Cache SQLite persistente. Substitui o buffer em RAM.
    /// Nome do arquivo inclui o MachineGuid da maquina para evitar misturar dados
    /// ao copiar o exe/config para outra maquina (cache sempre comeca vazio la).</summary>
    private readonly EventCache _cache = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "smin_event_viewer", "events-" + ReadMachineGuid() + ".sqlite"));

    /// <summary>Le o MachineGuid do Windows (HKLM\Cryptography). Sem admin.</summary>
    private static string ReadMachineGuid()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
            if (key?.GetValue("MachineGuid") is string g && !string.IsNullOrWhiteSpace(g))
                return SanitizeFileName(g);
        }
        catch { /* fallback abaixo */ }
        return "unknown";
    }

    private static string SanitizeFileName(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s)
            sb.Append(System.IO.Path.GetInvalidFileNameChars().Contains(c) ? '_' : c);
        return sb.ToString();
    }

    /// <summary>Chave da carga atual (ex: "file:C:\\x.evtx" ou "channel:System").</summary>
    private string _currentLoadKey = "";
    /// <summary>Quantos itens do cache ja foram promovidos para Events.</summary>
    private int _cacheShown;
    /// <summary>Ultimo id lido do cache (keyset pagination - custo O(1) por pagina).</summary>
    private long _lastCacheId;
    /// <summary>Tamanho do incremento/pagina (~3 telas de 100 linhas cada).</summary>
    private const int PageSize = 300;

    /// <summary>Total de eventos carregados no cache para a carga atual.</summary>
    public int BufferedCount => string.IsNullOrEmpty(_currentLoadKey) ? 0 : _cache.Count(_currentLoadKey);
    /// <summary>True quando ainda ha eventos no cache nao promovidos para a grid.</summary>
    public bool HasMoreToLoad => _cacheShown < BufferedCount;

    private EventRecord? _selectedEvent;
    private string _searchText = string.Empty;
    private string _excludeText = string.Empty;
    private string _idFilterText = string.Empty;
    private string _excludeIdFilterText = string.Empty;
    private string _providerFilterText = string.Empty;
    private int _minOccurrences;
    private string _statusText = "Pronto. Abra um arquivo .evtx ou selecione um log do Windows.";
    private string _filterDescription = "sem filtro";
    private bool _isLoading;
    private int _progress;
    private bool _criticalChecked = true, _errorChecked = true, _warningChecked = true,
                 _infoChecked = true, _verboseChecked = true;
    private bool _autoApplyFilter = true;
    private LogNode? _selectedLog;

    public ObservableCollection<EventRecord> Events { get; } = [];
    public ICollectionView EventsView { get; }
    public ObservableCollection<LogNode> LogTree { get; } = [];
    public ObservableCollection<string> LogMessages { get; } = [];
    public ObservableCollection<SeverityToggle> SeverityToggles { get; }

    public EventRecord? SelectedEvent { get => _selectedEvent; set => Set(ref _selectedEvent, value); }
    public LogNode? SelectedLog { get => _selectedLog; set => Set(ref _selectedLog, value); }

    public string SearchText
    {
        get => _searchText;
        set { if (!Set(ref _searchText, value)) return; if (_autoApplyFilter) _searchDebounce.IsEnabled = true; }
    }
    public string ExcludeText
    {
        get => _excludeText;
        set { if (!Set(ref _excludeText, value)) return; if (_autoApplyFilter) _searchDebounce.IsEnabled = true; }
    }
    public string IdFilterText { get => _idFilterText; set { if (Set(ref _idFilterText, value) && _autoApplyFilter) RefreshFilter(); } }
    public string ExcludeIdFilterText { get => _excludeIdFilterText; set { if (Set(ref _excludeIdFilterText, value) && _autoApplyFilter) RefreshFilter(); } }
    public string ProviderFilterText { get => _providerFilterText; set { if (Set(ref _providerFilterText, value) && _autoApplyFilter) RefreshFilter(); } }
    public int MinOccurrences { get => _minOccurrences; set { if (Set(ref _minOccurrences, value) && _autoApplyFilter) RefreshFilter(); } }

    public string StatusText { get => _statusText; set => Set(ref _statusText, value); }
    public string FilterDescription { get => _filterDescription; set => Set(ref _filterDescription, value); }
    public bool IsLoading { get => _isLoading; set => Set(ref _isLoading, value); }
    public int Progress { get => _progress; set => Set(ref _progress, value); }
    public bool AutoApplyFilter { get => _autoApplyFilter; set => Set(ref _autoApplyFilter, value); }

    public string AppVersion { get; }
    public string BuildDate { get; }
    public string Author => "Mauricio Menon";

    public ObservableCollection<ColumnToggle> Columns { get; } =
    [
        new("RecordId", "#", true),
        new("TimeCreated", "Hora", true),
        new("ProviderName", "Source", true),
        new("EventId", "ID", true),
        new("LevelDisplayName", "Level", true),
        new("LogName", "Log", false),
        new("MachineName", "Maquina", false),
        new("Message", "Mensagem", true)
    ];

    public ICommand OpenCommand { get; }
    public ICommand OpenChannelCommand { get; }
    public ICommand LoadLocalCommand { get; }
    public ICommand RefreshCommand { get; }
    public ICommand ApplyFilterCommand { get; }
    public ICommand ClearFilterCommand { get; }
    public ICommand UndoFilterCommand { get; }
    public ICommand FilterByIdCommand { get; }
    public ICommand ExportCsvCommand { get; }
    public ICommand ExportJsonCommand { get; }
    public ICommand ExportXmlCommand { get; }
    public ICommand ExportIdsCommand { get; }
    public ICommand CancelLoadCommand { get; }
    public ICommand ShowAboutCommand { get; }
    public ICommand ClearLogCommand { get; }

    public MainViewModel()
    {
        EventsView = CollectionViewSource.GetDefaultView(Events);
        EventsView.Filter = FilterPredicate;

        _searchDebounce.Tick += (_, _) => { _searchDebounce.IsEnabled = false; RefreshFilter(); };
        _idsDebounce.Tick += (_, _) => { _idsDebounce.IsEnabled = false; UpdateVisibleEventIdsAsync(); };

        var asm = Assembly.GetExecutingAssembly();
        AppVersion = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                     ?? asm.GetName().Version?.ToString() ?? "0.0.0";
        // AppContext.BaseDirectory funciona em single-file (Assembly.Location e vazio la).
        var exePath = System.IO.Path.Combine(AppContext.BaseDirectory, "smin_event_viewer.exe");
        var probe = File.Exists(exePath) ? exePath : AppContext.BaseDirectory;
        BuildDate = File.GetLastWriteTimeUtc(probe).ToString("yyyy-MM-dd");

        SeverityToggles =
        [
            new(EventSeverity.Critical,   true,  _ => { _criticalChecked = _; if (_autoApplyFilter) RefreshFilter(); }),
            new(EventSeverity.Error,      true,  _ => { _errorChecked   = _; if (_autoApplyFilter) RefreshFilter(); }),
            new(EventSeverity.Warning,    true,  _ => { _warningChecked = _; if (_autoApplyFilter) RefreshFilter(); }),
            new(EventSeverity.Information,true,  _ => { _infoChecked    = _; if (_autoApplyFilter) RefreshFilter(); }),
            new(EventSeverity.Verbose,    true,  _ => { _verboseChecked = _; if (_autoApplyFilter) RefreshFilter(); }),
        ];

        OpenCommand = new RelayCommand(_ => OpenFile());
        OpenChannelCommand = new RelayCommand(OpenChannelNode);
        LoadLocalCommand = new RelayCommand(_ => LoadLocalMachine());
        RefreshCommand = new RelayCommand(_ => ReloadLast(), _ => _lastLoad != null && !IsLoading);
        ApplyFilterCommand = new RelayCommand(_ => RefreshFilter());
        ClearFilterCommand = new RelayCommand(_ => ClearFilter());
        UndoFilterCommand = new RelayCommand(_ => UndoFilter(), _ => _undoSnapshot != null);
        FilterByIdCommand = new RelayCommand(p => FilterById(p));
        ExportCsvCommand = new RelayCommand(_ => Export(".csv"), _ => Events.Count > 0);
        ExportJsonCommand = new RelayCommand(_ => Export(".json"), _ => Events.Count > 0);
        ExportXmlCommand = new RelayCommand(_ => Export(".xml"), _ => Events.Count > 0);
        ExportIdsCommand = new RelayCommand(_ => ExportIds(), _ => Events.Count > 0);
        CancelLoadCommand = new RelayCommand(_ => _cts?.Cancel(), _ => IsLoading);
        ShowAboutCommand = new RelayCommand(_ => ShowAbout());
        ClearLogCommand = new RelayCommand(_ => LogMessages.Clear());

        BuildLogTree();
        // Pre-carrega os channels de aplicativos/servicos em background (nao trava o startup,
        // elimina o caminho faulted do expandir do no).
        LoadAppServiceLogs();
        // Pre-carrega o log System da maquina local para mostrar algo na tela assim que
        // o usuario abre o app (nao precisa clicar). Carga incremental ja mostra dados.
        LoadLocalMachine();
        // Warm-up em background: pre-aquece outros logs comuns (Application, Security, Setup)
        // no cache SQLite. Assim, ao clicar neles depois, a primeira pagina aparece imediata.
        WarmUpLocalLogs();
        // Restaura o ultimo log selecionado (ex: apos reiniciar como admin volta pro mesmo).
        RestoreLastLog();
    }

    /// <summary>Restaura o ultimo log carregado salvo no SQLite (meta:last_load).</summary>
    private void RestoreLastLog()
    {
        var saved = _cache.GetMeta("last_load");
        if (string.IsNullOrEmpty(saved)) return;
        var parts = saved.Split('|', 2);
        if (parts.Length != 2) return;
        if (!Enum.TryParse<LoadKind>(parts[0], out var kind)) return;
        var source = parts[1];
        // So restaura channels (arquivos podem ter sumido). O System ja foi carregado acima;
        // para outro channel dispara via cache-hit (instantaneo se warm-up ja gravou).
        if (kind == LoadKind.Channel && source != "System")
        {
            Log($"Restaurando ultimo log: {source}");
            StartLoad(() => _reader.ReadChannel(source, _cts!.Token), source,
                new LoadRequest { Kind = LoadKind.Channel, Source = source });
        }
    }

    /// <summary>
    /// Pre-aquece logs comuns da maquina local em background (nao interfere na UI).
    /// Cada log e gravado no cache com sua propria chave; ao selecionar o log depois,
    /// StartLoad detecta cache-hit e mostra dados instantaneamente.
    /// </summary>
    private void WarmUpLocalLogs()
    {
        foreach (var channel in new[] { "Application", "Security", "Setup" })
        {
            var key = $"{LoadKind.Channel}:{channel}";
            var ch = channel;
            Task.Run(() =>
            {
                try
                {
                    var batch = new List<EventRecord>(2000);
                    foreach (var rec in _reader.ReadChannel(ch, CancellationToken.None))
                    {
                        batch.Add(rec);
                        if (batch.Count >= 2000)
                        {
                            var snap = batch; batch = new(2000);
                            _cache.InsertBatch(key, snap);
                        }
                    }
                    if (batch.Count > 0) _cache.InsertBatch(key, batch);
                    Log($"Warm-up pronto: {ch} ({_cache.Count(key)} eventos no cache)");
                }
                catch (EvtxReadException ex)
                {
                    // Acesso negado (ex: Security sem admin) e esperado - loga como info, nao erro.
                    Log($"Warm-up {ch} indisponivel: {ex.Message} (requer admin?)");
                }
                catch (Exception ex)
                {
                    Log($"Warm-up {ch} falhou: {ex.Message}");
                }
            });
        }
    }

    // ---- Log de erros ----
    public void Log(string msg)
    {
        System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            var stamp = DateTime.Now.ToString("HH:mm:ss");
            LogMessages.Insert(0, $"[{stamp}] {msg}");
            if (LogMessages.Count > 500) LogMessages.RemoveAt(LogMessages.Count - 1);
        });
    }

    // ---- Arvore de logs (estilo eventvwr) ----
    private void BuildLogTree()
    {
        // Helper: cria um grupo de log e marca como expandido por padrao (mostra filhos).
        static LogNode Group(string name, bool isDynamic = false) =>
            new(name, isGroup: true, isDynamic: isDynamic) { IsExpanded = true };
        LogTree.Clear();

        // 1. Logs do Windows (channels classicos)
        var winLogs = Group("Logs do Windows");
        winLogs.Children.Add(new LogNode("Aplicativo", channelName: "Application"));
        winLogs.Children.Add(new LogNode("Seguranca", channelName: "Security"));
        winLogs.Children.Add(new LogNode("Instalacao", channelName: "Setup"));
        winLogs.Children.Add(new LogNode("Sistema", channelName: "System"));
        winLogs.Children.Add(new LogNode("Eventos Encaminhados", channelName: "ForwardedEvents"));
        LogTree.Add(winLogs);

        // 2. Filtros personalizados de seguranca (Security) com nomes descritivos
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
        LogTree.Add(security);

        // 3. Filtros personalizados de Sistema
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
        LogTree.Add(sysFilters);

        // 4. Filtros de Hardware e Disco
        var hw = Group("Filtros de Hardware e Disco");
        hw.Children.Add(new LogNode("Erros de disco e bad blocks",
            channelName: "System", filterIds: "7,11,9,15,51,52,153,129,1001",
            description: "Erros de leitura/gravacao, bad blocks, timeouts de disco (disk, Ntfs, disk Controller)."));
        hw.Children.Add(new LogNode("Eventos de Plug and Play",
            channelName: "System", filterIds: "20001,20002,20003,20010,20011,20012,20013,20014,20015",
            description: "Deteccao/instalacao/remocao de dispositivos PnP."));
        LogTree.Add(hw);

        // 5. Filtros de Energia e Bateria
        var power = Group("Filtros de Energia");
        power.Children.Add(new LogNode("Reinicios e quedas de energia",
            channelName: "System", filterIds: "41,6008,1001",
            description: "Kernel-Power 41 (reinicio inesperado), BugCheck, desligamento sujo."));
        power.Children.Add(new LogNode("Suspensao, hibernacao e bateria",
            channelName: "System", filterIds: "42,107,109,131,506,507",
            description: "Entrada/saida de suspensao, hibernacao, eventos de bateria."));
        LogTree.Add(power);

        // 6. Filtros de Rede e Conectividade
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
        LogTree.Add(net);

        // 7. Filtros de Windows Update e Instalacoes
        var upd = Group("Filtros de Windows Update");
        upd.Children.Add(new LogNode("Busca e download de atualizacoes",
            channelName: "Setup", filterIds: "1,2,3",
            description: "Inicio/fim de busca e download de pacotes do Windows Update (canal Setup)."));
        upd.Children.Add(new LogNode("Falhas de instalacao",
            channelName: "Setup", filterIds: "3,4,5,7",
            description: "Atualizacoes que falharam ao instalar ou exigiram reboot."));
        LogTree.Add(upd);

        // 8. Filtros de Aplicativo (crashes)
        var appCrash = Group("Filtros de Aplicativo");
        appCrash.Children.Add(new LogNode("Travamentos e excecoes (.NET, etc)",
            channelName: "Application", filterIds: "1000,1001,1002,1023,1026",
            description: "Aplicativos que pararam de funcionar, CLR exceptions, AppCrash."));
        appCrash.Children.Add(new LogNode("Erros comuns de servicos de app",
            channelName: "Application", filterIds: "3000,3001,3002,3003,3004,3005,3333,3334",
            description: "Erros genericos reportados por aplicativos no log Application."));
        LogTree.Add(appCrash);

        // 9. Filtros de Instalacao/Desinstalacao de Software
        var sw = Group("Filtros de Software e Instalacao");
        sw.Children.Add(new LogNode("Instalacao e remocao de pacotes MSI",
            channelName: "Application", filterIds: "1033,1034,11707,11708,11724,11725,11729,11730",
            description: "MsiInstaller: instalacoes/remocoes concluidas ou falhas de pacotes MSI."));
        sw.Children.Add(new LogNode("Tarefas agendadas (Task Scheduler)",
            channelName: "System", filterIds: "100,102,103,107,108,129,130,200,201,202,329",
            description: "Tarefas agendadas iniciadas/concluidas/falhadas pelo agendador de tarefas."));
        LogTree.Add(sw);

        // 10. Filtros de Seguranca do Windows (Defender)
        var def = Group("Filtros de Seguranca Windows Defender");
        def.Children.Add(new LogNode("Deteccao de ameacas e malware",
            channelName: "Application", filterIds: "1116,1117,1118,1119,1150,1151,2000,2001",
            description: "Microsoft-Windows-Windows Defender: malware detectado, removido, alteracoes de estado."));
        def.Children.Add(new LogNode("Atualizacoes de assinatura",
            channelName: "Application", filterIds: "2000,2001,2002,2003,2004,2005",
            description: "Sucesso/falha de atualizacao das assinaturas de virus do Defender."));
        LogTree.Add(def);

        // 11. Filtros de Politicas de Grupo (GPO)
        var gpo = Group("Filtros de Politicas de Grupo");
        gpo.Children.Add(new LogNode("Aplicacao de politicas (GPO)",
            channelName: "System", filterIds: "1500,1501,1502,1503,4112,5312,5313,7016",
            description: "Sucesso/falha no processamento de GPOs de computador e usuario (Group Policy)."));
        gpo.Children.Add(new LogNode("Mapeamento de unidades e scripts de logon",
            channelName: "System", filterIds: "8192,8193,8194,4099,4112",
            description: "Scripts de logon, mapeamentos de rede aplicados via GPO."));
        LogTree.Add(gpo);

        // 12. Filtros de Recursos e Desempenho
        var perf = Group("Filtros de Desempenho e Recursos");
        perf.Children.Add(new LogNode("Esgotamento de memoria (Resource Exhaustion)",
            channelName: "System", filterIds: "2004,2005,2000,2001,2002,2003",
            description: "Diagnosis-Performance: memoria quase esgotada, commit limit atingido."));
        perf.Children.Add(new LogNode("Lentidao de inicializacao e desligamento",
            channelName: "System", filterIds: "100,101,102,103,109,200,201,202",
            description: "Eventos de boot/shutdown lentos (Diagnosis-Performance / Kernel-Boot)."));
        LogTree.Add(perf);

        // 13. Filtros de Servicos e Drivers (detalhado)
        var svc = Group("Filtros de Servicos e Drivers");
        svc.Children.Add(new LogNode("Servicos parados/crash",
            channelName: "System", filterIds: "7031,7032,7034,7036,7040,7041,7045",
            description: "Service Control Manager: servicos que pararam, travaram, foram alterados ou novos."));
        svc.Children.Add(new LogNode("Falhas de driver e PnP",
            channelName: "System", filterIds: "7000,7001,7002,7009,7022,7023,7024,7026,20001,20002",
            description: "Servicos/drivers que falharam ao iniciar, eventos de Plug and Play."));
        LogTree.Add(svc);

        // 14. Filtros de Ativacao do Windows e Licenca
        var lic = Group("Filtros de Ativacao e Licenca");
        lic.Children.Add(new LogNode("Estado de ativacao do Windows",
            channelName: "Application", filterIds: "8192,8193,8194,8195,8196,8197,8198,8199",
            description: "LicenseActivation/Spp: ativacao, KMS, status de licenca do Windows/Office."));
        LogTree.Add(lic);

        // 9. Logs de Aplicativos e Servicos (dinamico, carrega ao expandir; inicia recolhido)
        var apps = new LogNode("Logs de Aplicativos e Servicos", isGroup: true, isDynamic: true) { IsExpanded = false };
        LogTree.Add(apps);
    }

    /// <summary>Carrega canais dinamicos em background (para "Logs de Aplicativos e Servicos").</summary>
    public void LoadAppServiceLogs()
    {
        var appsNode = LogTree.FirstOrDefault(n => n.IsDynamic);
        if (appsNode == null || appsNode.Children.Count > 0) return;

        Task<IReadOnlyList<string>> LoadTask()
        {
            return Task.Run<IReadOnlyList<string>>(() =>
            {
                try { return _reader.EnumerateChannels(); }
                catch (Exception ex) { Log("ERRO EnumerateChannels (thread): " + ex.ToString()); return Array.Empty<string>(); }
            });
        }

        LoadTask().ContinueWith(t =>
        {
            if (t.IsFaulted)
            {
                Log("ERRO EnumerateChannels: " + (t.Exception?.ToString() ?? "?"));
                return;
            }
            if (t.IsCanceled) return;
            var channels = t.Result;
            if (channels == null || channels.Count == 0) return;
            var padrao = new HashSet<string> { "Application", "Security", "Setup", "System", "ForwardedEvents" };
            foreach (var c in channels.Where(c => !padrao.Contains(c))
                                      .OrderBy(c => c, StringComparer.OrdinalIgnoreCase))
                appsNode.Children.Add(new LogNode(c, channelName: c));
            appsNode.IsExpanded = false; // carregado mas nao expandido automaticamente
            OnPropertyChanged(nameof(LogTree));
            Log($"Canais carregados: {appsNode.Children.Count} (em 'Logs de Aplicativos e Servicos')");
        }, _uiScheduler);
    }

    // ---- Carga de eventos (thread-safe via Dispatcher) ----
    private void StartLoad(Func<IEnumerable<EventRecord>> producer, string label, LoadRequest? request = null, bool forceReload = false)
    {
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _lastLoad = request;
        var dispatcher = System.Windows.Application.Current?.Dispatcher;

        // Chave de carga: usa request.Kind+Source se houver, senao label.
        var loadKey = request != null ? $"{request.Kind}:{request.Source}" : $"adhoc:{label}";
        // Persiste o ultimo log (para restaurar apos reiniciar como admin).
        if (request != null) _cache.SetMeta("last_load", $"{request.Kind}|{request.Source}");

        // Cache-hit: se ja temos eventos gravados para esta chave e nao e recarga
        // explicita (Atualizar), mostra a primeira pagina instantaneamente sem releitura.
        int cached = _cache.Count(loadKey);
        if (cached > 0 && !forceReload)
        {
            _currentLoadKey = loadKey;
            _cacheShown = 0;
            _lastCacheId = 0;
            Events.Clear();
            PromotePage();
            StatusText = $"{Events.Count:N0} eventos (cache).";
            Log($"Cache-hit {loadKey}: {cached} eventos. Sem releitura.");
            OnPropertyChanged(nameof(BufferedCount));
            OnPropertyChanged(nameof(HasMoreToLoad));
            IsLoading = false;
            return;
        }

        _currentLoadKey = loadKey;
        _cache.ClearLoad(loadKey);
        _cacheShown = 0;
        _lastCacheId = 0;
        Events.Clear();
        IsLoading = true;
        Progress = 0;
        StatusText = $"Carregando: {label}...";
        Log($"Iniciando carga: {label}");

        Task.Run(() =>
        {
            int count = 0;
            var batch = new List<EventRecord>(2000);
            foreach (var rec in producer())
            {
                token.ThrowIfCancellationRequested();
                batch.Add(rec);
                count++;
                if (batch.Count >= 2000)
                {
                    var snap = batch; batch = new(2000);
                    _cache.InsertBatch(loadKey, snap);
                    var c = count;
                    dispatcher?.BeginInvoke(() =>
                    {
                        if (HasMoreToLoad) PromotePage();
                        Progress = c;
                        StatusText = $"Carregando... {c:N0} lidos, {Events.Count:N0} exibindo";
                    });
                }
            }
            if (batch.Count > 0)
                _cache.InsertBatch(loadKey, batch);
            return count;
        }, token).ContinueWith(t =>
        {
            IsLoading = false;
            if (t.IsCanceled) { StatusText = $"Cancelado. {BufferedCount:N0} lidos."; Log("Carga cancelada."); return; }
            if (t.IsFaulted)
            {
                var ex = t.Exception?.InnerException ?? t.Exception;
                // EvtxReadException (ex: acesso negado ao Security sem admin): mensagem
                // curta e amigavel, sem poluir o log com stack trace.
                if (ex is EvtxReadException ere)
                {
                    StatusText = "Indisponivel: " + ere.Message;
                    bool acessoNegado = ere.Message.Contains("acesso negado", StringComparison.OrdinalIgnoreCase)
                                     || ere.Message.Contains("access denied", StringComparison.OrdinalIgnoreCase);
                    if (acessoNegado)
                    {
                        Log("Carga exige administrador: " + label);
                        AdminElevationRequested?.Invoke(label);
                    }
                    else
                    {
                        Log("Carga indisponivel: " + ere.Message + " (tente executar como administrador)");
                    }
                }
                else
                {
                    StatusText = "Erro: " + (ex?.Message ?? "?");
                    Log("ERRO carga: " + (ex?.ToString() ?? "?"));
                }
                return;
            }
            Log($"Carga OK: {BufferedCount} eventos no cache.");

            // Aplica filtro personalizado de IDs (se a carga veio de um no de filtro).
            if (!string.IsNullOrEmpty(_pendingFilterIds))
            {
                IdFilterText = _pendingFilterIds!;
                Log("Filtro personalizado aplicado: " + _pendingFilterIds);
                if (!string.IsNullOrEmpty(_pendingDescription))
                    Log("Desc: " + _pendingDescription);
            }
            // Promove primeira pagina (~3 telas) para a grid. Resto carrega ao rolar.
            PromotePage();
        }, _uiScheduler);
    }

    /// <summary>Promove a proxima pagina do cache SQLite para Events (lazy loading keyset).</summary>
    public void PromotePage()
    {
        if (string.IsNullOrEmpty(_currentLoadKey)) return;
        // Keyset pagination (WHERE id > lastId): custo O(1) mesmo em paginas profundas.
        var (page, nextId) = _cache.PageAfter(_currentLoadKey, _lastCacheId, PageSize);
        if (page.Count == 0) return;
        foreach (var r in page) Events.Add(r);
        _cacheShown += page.Count;
        _lastCacheId = nextId;
        RefreshFilter();
        OnPropertyChanged(nameof(HasMoreToLoad));
        OnPropertyChanged(nameof(BufferedCount));
    }

    private void OpenFile()
    {
        var dlg = new OpenFileDialog
        {
            Filter = "Windows Event Log (*.evtx)|*.evtx|Todos (*.*)|*.*",
            Title = "Selecionar arquivo .evtx"
        };
        if (dlg.ShowDialog() != true) return;
        var path = dlg.FileName;
        Log($"Abrindo arquivo: {path}");
        StartLoad(() => _reader.Read(path, _cts!.Token), Path.GetFileName(path),
            new LoadRequest { Kind = LoadKind.File, Source = path });
    }

    private void OpenChannelNode(object? param)
    {
        if (param is not LogNode node || string.IsNullOrEmpty(node.ChannelName)) return;
        var channel = node.ChannelName!;

        // Filtro personalizado: aplica os IDs apos a carga.
        if (!string.IsNullOrEmpty(node.FilterIds))
        {
            _pendingFilterIds = node.FilterIds;
            _pendingDescription = node.Description;
        }
        else
        {
            _pendingFilterIds = null;
            _pendingDescription = null;
        }

        Log($"Lendo channel ao vivo: {channel}" +
            (node.FilterIds != null ? $" (filtro: {node.FilterIds})" : ""));
        StartLoad(() => _reader.ReadChannel(channel, _cts!.Token), channel,
            new LoadRequest { Kind = LoadKind.Channel, Source = channel, FilterIds = node.FilterIds });
    }

    /// <summary>IDs a aplicar apos a proxima carga (filtros personalizados).</summary>
    private string? _pendingFilterIds;
    private string? _pendingDescription;

    /// <summary>Carrega o log System da maquina local (botao "Maquina local").</summary>
    private void LoadLocalMachine()
    {
        const string channel = "System";
        Log("Carregando maquina local: " + channel);
        StartLoad(() => _reader.ReadChannel(channel, _cts!.Token), channel,
            new LoadRequest { Kind = LoadKind.Channel, Source = channel });
    }

    /// <summary>Recarrega a ultima carga (botao "Atualizar").</summary>
    private void ReloadLast()
    {
        if (_lastLoad is null) return;
        var req = _lastLoad;
        // Restaura filtro personalizado pendente para re-aplicar apos a carga.
        _pendingFilterIds = req.FilterIds;
        Log("Atualizando: " + req.Source);
        StartLoad(
            () => req.Kind == LoadKind.File
                ? _reader.Read(req.Source, _cts!.Token)
                : _reader.ReadChannel(req.Source, _cts!.Token),
            req.Source, req, forceReload: true);
    }

    private EventFilter BuildFilter()
    {
        var sevs = new HashSet<EventSeverity>();
        if (_criticalChecked) sevs.Add(EventSeverity.Critical);
        if (_errorChecked) sevs.Add(EventSeverity.Error);
        if (_warningChecked) sevs.Add(EventSeverity.Warning);
        if (_infoChecked) sevs.Add(EventSeverity.Information);
        if (_verboseChecked) sevs.Add(EventSeverity.Verbose);

        HashSet<string>? providers = null;
        if (!string.IsNullOrWhiteSpace(_providerFilterText))
            providers = _providerFilterText.Split(',', ';')
                .Select(s => s.Trim()).Where(s => s.Length > 0)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

        return new EventFilter
        {
            SearchText = _searchText ?? string.Empty,
            ExcludeText = _excludeText ?? string.Empty,
            EventIds = EventFilter.ParseIds(_idFilterText),
            ExcludeEventIds = EventFilter.ParseIds(_excludeIdFilterText),
            Severities = sevs.Count == EventLevel.AllSeverities.Count ? null : sevs,
            Providers = providers
        };
    }

    /// <summary>Snapshot de IDs validos para MinOccurrences (computado no RefreshFilter).</summary>
    private IReadOnlySet<int>? _idsAboveMin;
    /// <summary>Cache do EventFilter construido uma vez por refresh (nao recompoe por item).</summary>
    private EventFilter _filterCache = new();

    private bool FilterPredicate(object item)
    {
        if (item is not EventRecord e) return false;
        if (!_filterCache.Matches(e)) return false;
        // MinOccurrences: mantem so eventos cujo ID tem >= N ocorrencias no total carregado.
        if (_minOccurrences > 0 && _idsAboveMin is { } valid && !valid.Contains(e.EventId))
            return false;
        return true;
    }

    public void RefreshFilter()
    {
        // Recompoe o filtro UMA vez (antes do Refresh que reavalia todos itens via FilterPredicate).
        _filterCache = BuildFilter();
        // Pre-computa set de IDs que atingem o minimo de ocorrencias (sobre todos os Events).
        if (_minOccurrences > 0)
        {
            var counts = new Dictionary<int, int>();
            foreach (var e in Events)
                counts[e.EventId] = counts.GetValueOrDefault(e.EventId) + 1;
            _idsAboveMin = counts.Where(kv => kv.Value >= _minOccurrences)
                                 .Select(kv => kv.Key).ToHashSet();
        }
        else _idsAboveMin = null;

        EventsView.Refresh();
        UpdateCounts();
        // Recalculo de IDs vai em thread separada com debounce (listas enormes).
        _idsDebounce.IsEnabled = true;
    }

    /// <summary>Caixa lateral: EventIDs presentes na tela atual (frequencia decrescente).</summary>
    public ObservableCollection<EventIdCount> VisibleEventIds { get; } = [];

    private void UpdateVisibleEventIds()
    {
        // Itera sobre Events (bruto) aplicando o filtro uma unica vez - evita
        // reentrar no FilterPredicate via EventsView.OfType (caro em grandes listas).
        var filter = BuildFilter();
        var counts = new Dictionary<int, int>();
        foreach (var e in Events)
        {
            if (!filter.Matches(e)) continue;
            if (_minOccurrences > 0 && _idsAboveMin is { } valid && !valid.Contains(e.EventId))
                continue;
            counts[e.EventId] = counts.GetValueOrDefault(e.EventId) + 1;
        }
        VisibleEventIds.Clear();
        foreach (var kv in counts.OrderByDescending(x => x.Value))
            VisibleEventIds.Add(new EventIdCount(kv.Key, kv.Value));
    }

    /// <summary>
    /// Recalculo de IDs em thread separada (cancelavel). Snapshot dos filtros e dos
    /// eventos e feito na UI thread; a contagem roda fora dela; resultado volta no Dispatcher.
    /// </summary>
    private void UpdateVisibleEventIdsAsync()
    {
        _idsCts?.Cancel();
        _idsCts = new CancellationTokenSource();
        var token = _idsCts.Token;

        var filter = BuildFilter();
        var idsAboveMin = _idsAboveMin;
        var minOccurrences = _minOccurrences;
        // Snapshot imutavel da lista para evitar races durante a iteracao.
        var snapshot = Events.ToArray();

        Task.Run(() =>
        {
            token.ThrowIfCancellationRequested();
            var counts = new Dictionary<int, int>();
            foreach (var e in snapshot)
            {
                if (!filter.Matches(e)) continue;
                if (minOccurrences > 0 && idsAboveMin is { } valid && !valid.Contains(e.EventId))
                    continue;
                counts[e.EventId] = counts.GetValueOrDefault(e.EventId) + 1;
            }
            return counts.OrderByDescending(x => x.Value)
                         .Select(kv => new EventIdCount(kv.Key, kv.Value))
                         .ToList();
        }, token).ContinueWith(t =>
        {
            if (t.IsCanceled || t.IsFaulted) return;
            VisibleEventIds.Clear();
            foreach (var item in t.Result) VisibleEventIds.Add(item);
        }, _uiScheduler);
    }

    private void UpdateCounts()
    {
        var filter = BuildFilter();
        int matched = Events.Count(filter.Matches);
        FilterDescription = filter.Description();
        StatusText = Events.Count == 0
            ? "Nenhum evento carregado."
            : $"{matched:N0} de {Events.Count:N0} eventos";
    }

    private void ClearFilter()
    {
        _searchText = string.Empty; _excludeText = string.Empty;
        _idFilterText = string.Empty; _excludeIdFilterText = string.Empty; _providerFilterText = string.Empty;
        _minOccurrences = 0;
        OnPropertyChanged(nameof(SearchText)); OnPropertyChanged(nameof(ExcludeText));
        OnPropertyChanged(nameof(IdFilterText)); OnPropertyChanged(nameof(ExcludeIdFilterText)); OnPropertyChanged(nameof(ProviderFilterText));
        OnPropertyChanged(nameof(MinOccurrences));
        foreach (var t in SeverityToggles) t.IsChecked = true;
        _criticalChecked = _errorChecked = _warningChecked = _infoChecked = _verboseChecked = true;
        _undoSnapshot = null;
        RefreshFilter();
    }

    /// <summary>Snapshot dos filtros para permitir "Desfazer" (ex: apos clicar num ID).</summary>
    private FilterSnapshot? _undoSnapshot;

    /// <summary>Salva estado atual dos filtros para permitir desfazer.</summary>
    private void SnapshotForUndo()
    {
        _undoSnapshot = new FilterSnapshot
        {
            SearchText = _searchText,
            ExcludeText = _excludeText,
            IdFilterText = _idFilterText,
            ExcludeIdFilterText = _excludeIdFilterText,
            ProviderFilterText = _providerFilterText,
            MinOccurrences = _minOccurrences,
            SeverityToggles = SeverityToggles.Select(t => t.IsChecked).ToArray()
        };
        OnPropertyChanged(nameof(UndoFilterCommand));
    }

    /// <summary>Restaura o estado anterior dos filtros (botao Desfazer).</summary>
    private void UndoFilter()
    {
        if (_undoSnapshot is null) return;
        var s = _undoSnapshot;
        _searchText = s.SearchText; _excludeText = s.ExcludeText;
        _idFilterText = s.IdFilterText; _excludeIdFilterText = s.ExcludeIdFilterText;
        _providerFilterText = s.ProviderFilterText;
        _minOccurrences = s.MinOccurrences;
        OnPropertyChanged(nameof(SearchText)); OnPropertyChanged(nameof(ExcludeText));
        OnPropertyChanged(nameof(IdFilterText)); OnPropertyChanged(nameof(ExcludeIdFilterText));
        OnPropertyChanged(nameof(ProviderFilterText)); OnPropertyChanged(nameof(MinOccurrences));
        for (int i = 0; i < SeverityToggles.Count && i < s.SeverityToggles.Length; i++)
            SeverityToggles[i].IsChecked = s.SeverityToggles[i];
        _undoSnapshot = null;
        OnPropertyChanged(nameof(UndoFilterCommand));
        RefreshFilter();
    }

    /// <summary>Clica num EventID da caixa lateral: filtra so por ele (snapshot p/ desfazer).</summary>
    private void FilterById(object? param)
    {
        if (param is EventIdCount ec)
        {
            SnapshotForUndo();
            IdFilterText = ec.EventId.ToString();
        }
    }

    private void Export(string ext)
    {
        var stamp = DateTime.Now.ToString("yyyyMMddTHHmm", System.Globalization.CultureInfo.InvariantCulture);
        var dlg = new SaveFileDialog
        {
            Filter = ext switch
            {
                ".csv" => "CSV (*.csv)|*.csv",
                ".json" => "JSON (*.json)|*.json",
                ".xml" => "XML (*.xml)|*.xml",
                _ => "Todos (*.*)|*.*"
            },
            FileName = $"eventos_filtrados_{stamp}{ext}"
        };
        if (dlg.ShowDialog() != true) return;
        var filtered = EventsView.OfType<EventRecord>().ToList();
        try
        {
            switch (ext)
            {
                case ".csv": ExportService.ToCsv(filtered, dlg.FileName); break;
                case ".json": ExportService.ToJson(filtered, dlg.FileName); break;
                case ".xml":
                    // Wrap dos XMLs individuais num unico <Events> root.
                    var sb = new StringBuilder();
                    sb.Append("<Events>");
                    foreach (var e in filtered)
                    {
                        var body = e.Xml ?? "<Event/>";
                        if (body.StartsWith("<Event", StringComparison.OrdinalIgnoreCase))
                            sb.Append(body);
                        else
                            sb.Append("<Event>").Append(body).Append("</Event>");
                    }
                    sb.Append("</Events>");
                    File.WriteAllText(dlg.FileName, sb.ToString(), System.Text.Encoding.UTF8);
                    break;
            }
            StatusText = $"Exportado {filtered.Count:N0} eventos.";
            Log($"Export {ext}: {filtered.Count} eventos -> {Path.GetFileName(dlg.FileName)}");
        }
        catch (Exception ex)
        {
            StatusText = "Falha export: " + ex.Message;
            Log("ERRO export: " + ex);
        }
    }

    /// <summary>Exporta a contagem de EventIDs visiveis como CSV (id,quantidade) - util pra grafico no Excel.</summary>
    private void ExportIds()
    {
        var stamp = DateTime.Now.ToString("yyyyMMddTHHmm", System.Globalization.CultureInfo.InvariantCulture);
        var dlg = new SaveFileDialog
        {
            Filter = "CSV (*.csv)|*.csv",
            FileName = $"ids_contagem_{stamp}.csv"
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            var counts = new Dictionary<int, int>();
            foreach (var e in EventsView.OfType<EventRecord>())
                counts[e.EventId] = counts.GetValueOrDefault(e.EventId) + 1;
            using var w = new StreamWriter(dlg.FileName, false, System.Text.Encoding.UTF8);
            w.WriteLine("EventId,Quantidade");
            foreach (var kv in counts.OrderByDescending(x => x.Value))
                w.WriteLine($"{kv.Key},{kv.Value}");
            StatusText = $"IDs exportados: {counts.Count} unicos.";
            Log($"Export IDs: {counts.Count} IDs -> {Path.GetFileName(dlg.FileName)}");
        }
        catch (Exception ex)
        {
            StatusText = "Falha export IDs: " + ex.Message;
            Log("ERRO export IDs: " + ex);
        }
    }

    private void ShowAbout()
    {
        var msg = $"smin_event_viewer\nVersao: {AppVersion}   Build: {BuildDate}\nAutor: {Author}\n\n" +
                  "Leitor de arquivos .evtx e logs do Windows.\n" +
                  "Filtros personalizados, export CSV/JSON, leitura ao vivo da maquina local.\n\n" +
                  "https://gitlab.com/mauricio.menon/smin_event_viewer";
        System.Windows.MessageBox.Show(msg, "Sobre", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
    }
}

public sealed class SeverityToggle(EventSeverity severity, bool initial, Action<bool> onChange) : ViewModelBase
{
    public EventSeverity Severity { get; } = severity;
    private bool _isChecked = initial;
    public bool IsChecked { get => _isChecked; set { if (Set(ref _isChecked, value)) onChange(value); } }
}

public sealed class ColumnToggle : ViewModelBase
{
    public ColumnToggle(string key, string header, bool initial) { Key = key; Header = header; _isVisible = initial; }
    public string Key { get; }
    public string Header { get; }
    private bool _isVisible;
    public bool IsVisible { get => _isVisible; set => Set(ref _isVisible, value); }
}

/// <summary>No da arvore de logs (grupo ou channel). Nao é um UserControl - puro modelo.</summary>
public sealed class LogNode : ViewModelBase
{
    public LogNode(string name, string? channelName = null, bool isGroup = false,
                   bool isDynamic = false, string? customQuery = null,
                   string? filterIds = null, string? description = null)
    {
        Name = name; ChannelName = channelName; IsGroup = isGroup;
        IsDynamic = isDynamic; CustomQuery = customQuery;
        FilterIds = filterIds; Description = description;
    }
    public string Name { get; }
    public string? ChannelName { get; }
    public bool IsGroup { get; }
    public bool IsDynamic { get; }
    public string? CustomQuery { get; }
    /// <summary>Lista de EventIDs separados por virgula para filtros personalizados.</summary>
    public string? FilterIds { get; }
    /// <summary>Descricao humana do que o filtro faz (mostrada na caixa de ajuda).</summary>
    public string? Description { get; }
    /// <summary>Texto de tooltip (mouse-over) do no: descricao + IDs, se houver.</summary>
    public string ToolTipText =>
        string.IsNullOrEmpty(Description)
            ? (IsGroup ? "Grupo de logs" : "Clique para carregar: " + Name)
            : (FilterIds != null ? $"{Description}\nIDs: {FilterIds}" : Description);
    public ObservableCollection<LogNode> Children { get; } = [];
    private bool _isExpanded;
    public bool IsExpanded { get => _isExpanded; set => Set(ref _isExpanded, value); }
}

/// <summary>Descreve uma carga para permitir refresh ("Atualizar").</summary>
public sealed class LoadRequest
{
    public LoadKind Kind { get; init; }
    public string Source { get; init; } = string.Empty;
    public string? FilterIds { get; init; }
}

public enum LoadKind { File, Channel }

/// <summary>Linha da caixa lateral de EventIDs (id + contagem).</summary>
public sealed class EventIdCount(int id, int count) : ViewModelBase
{
    public int EventId { get; } = id;
    public int Count { get; } = count;
    public string Display => $"{EventId,-8} {Count,6}";
    public string ToolTipText => $"EventID {EventId}: {Count} ocorrencias. Clique 2x para filtrar so por este ID.";
}

/// <summary>Snapshot imutavel dos filtros para "Desfazer".</summary>
internal sealed class FilterSnapshot
{
    public string SearchText { get; init; } = string.Empty;
    public string ExcludeText { get; init; } = string.Empty;
    public string IdFilterText { get; init; } = string.Empty;
    public string ExcludeIdFilterText { get; init; } = string.Empty;
    public string ProviderFilterText { get; init; } = string.Empty;
    public int MinOccurrences { get; init; }
    public bool[] SeverityToggles { get; init; } = [];
}

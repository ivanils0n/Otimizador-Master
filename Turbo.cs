// Pontos de restauração e modo turbo.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Text.RegularExpressions;
using System.Threading;

static partial class Sistema
{
    public static string Pasta = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Otimizador"); // os testes usam outra

    static string Dados(string arquivo)
    {
        Directory.CreateDirectory(Pasta);
        return Path.Combine(Pasta, arquivo);
    }

    // Depois de uma queda de energia, o Windows pode deixar um arquivo só com zeros: essas linhas não valem.
    public static string[] LerLinhas(string arquivo) { var l = new string[0]; Insistir(() => { if (File.Exists(Dados(arquivo))) l = File.ReadAllLines(Dados(arquivo)); }); return l.Where(x => x.IndexOf('\0') < 0).ToArray(); }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool MoveFileExW(string de, string para, int opcoes);

    // Grava ao lado e troca de uma vez: se a energia cair no meio, fica o arquivo antigo inteiro, nunca um pela metade.
    public static void SalvarLinhas(string arquivo, IEnumerable<string> linhas)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(string.Concat(linhas.Select(l => l + Environment.NewLine)));
        string destino = Dados(arquivo), novo = destino + ".novo";
        Insistir(() =>
        {
            using (var f = new FileStream(novo, FileMode.Create, FileAccess.Write, FileShare.None)) { f.Write(bytes, 0, bytes.Length); f.Flush(true); } // no disco antes da troca
            if (!MoveFileExW(novo, destino, 9)) throw new IOException("Não consegui gravar " + destino + "."); // 1 = por cima do antigo; 8 = só volta com a troca no disco
        });
    }
    static void Apagar(string arquivo) { Insistir(() => File.Delete(Dados(arquivo))); }

    // O antivírus, a guarda dos serviços ou outra parte do programa podem estar com o arquivo aberto neste instante.
    static void Insistir(Action acao)
    {
        for (int i = 0; ; i++)
            try { acao(); return; }
            catch (Exception e) { if (i == 20 || !(e is IOException || e is UnauthorizedAccessException)) throw; Thread.Sleep(100); } // "acesso negado" também é a resposta para um arquivo sendo trocado agora
    }

    // ---------- Exceções do turbo ----------

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct EntradaProcesso
    {
        public int Tamanho, Uso, Id;
        public IntPtr Heap;
        public int Modulo, Threads, Pai, Prioridade, Opcoes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Exe;
    }
    [DllImport("kernel32.dll")]
    static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll")]
    static extern IntPtr CreateToolhelp32Snapshot(uint tipo, int id);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern bool Process32FirstW(IntPtr foto, ref EntradaProcesso e);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern bool Process32NextW(IntPtr foto, ref EntradaProcesso e);

    static List<EntradaProcesso> FotoProcessos()
    {
        var lista = new List<EntradaProcesso>();
        IntPtr foto = CreateToolhelp32Snapshot(2, 0); // TH32CS_SNAPPROCESS
        try
        {
            var e = new EntradaProcesso { Tamanho = Marshal.SizeOf(typeof(EntradaProcesso)) };
            for (bool ok = Process32FirstW(foto, ref e); ok; ok = Process32NextW(foto, ref e)) lista.Add(e);
        }
        finally { CloseHandle(foto); }
        return lista;
    }

    // Os aplicativos e tudo o que eles abriram: fechar um auxiliar (ex.: msedgewebview2) quebraria o aplicativo mantido.
    public static HashSet<int> ComAuxiliares(string[] nomes) { return ComAuxiliares(nomes.SelectMany(Processos).Select(p => p.Id)); }
    static HashSet<int> ComAuxiliares(IEnumerable<int> ids)
    {
        var manter = new HashSet<int>(ids);
        var porPai = FotoProcessos().ToLookup(e => e.Pai, e => e.Id);
        var fila = new Queue<int>(manter);
        while (fila.Count > 0) foreach (int id in porPai[fila.Dequeue()]) if (manter.Add(id)) fila.Enqueue(id);
        return manter;
    }

    // Programas de áudio, headset, Bluetooth, USB e rede. Fechar o FxSound, por exemplo, deixa o headset mudo,
    // porque o som do Windows passa por ele.
    // shortcut: reconhece pelo nome; um programa de marca fora da lista precisa ser marcado na tela "Jogo e turbo".
    const string Conexoes = @"audio|sound|speaker|headset|bluetooth|wi-?fi|wlan|ethernet|vpn|^RAV|^Rtk|Realtek|Nahimic|Voicemeeter|Dolby|^DTS|Waves|Sonar|Equalizer"
        + @"|SteelSeries|LGHUB|^Logi|Razer|iCUE|Corsair|HyperX|NGenuity|^JBL|ArmouryCrate|^Killer|UsbService|Forti(Client|Tray)|GlobalProtect|^PanGP|AnyConnect|csc_ui|WireGuard|Tailscale|ZeroTier|Cloudflare WARP|Netskope|Zscaler|^ZSA";

    public static bool Conexao(string nome) { return Regex.IsMatch(nome, Conexoes, RegexOptions.IgnoreCase); }

    // Também nunca são fechados sozinhos: touchpad e mesa digitalizadora, leitor de tela, controle de jogo, teclas do notebook, antivírus
    // e acesso remoto, que pode ser o único jeito de quem está longe mexer no PC.
    const string Apoio = @"^SynTP|^ETD|^Elan|^Apoint|touchpad|trackpad|^Wacom|^WTablet|^Pen_Tablet|^nvda(_|$)|^jfw$|hotkey|^DS4Windows|^BetterJoy|^reWASD|^JoyToKey"
        + @"|antivirus|^avast|^avg(ui|svc|tray)|kaspersky|^avp(ui)?$|bitdefender|^bdagent|^egui|^ekrn|^norton|^mcafee|^mcuicnt|sophos|^Sentinel(Agent|UI)|^CSFalcon|malwarebytes|^mbam|^avira|^PccNT"
        + @"|^AnyDesk|^TeamViewer|^UltraViewer|^RustDesk|^parsecd|^sunshine$";

    public static bool Essencial(string nome) { return Conexao(nome) || Regex.IsMatch(nome, Apoio, RegexOptions.IgnoreCase); }

    // As que você marcou mais os programas essenciais que estão abertos.
    public static string[] Excecoes()
    {
        return LerLinhas("excecoes.txt").Union(Processos(null).Select(p => p.ProcessName).Where(Essencial), StringComparer.OrdinalIgnoreCase).ToArray();
    }

    // Para escolher o que continua aberto. O que já foi escolhido aparece mesmo fechado, para poder desmarcar.
    public static List<Item> ListaTurbo()
    {
        var abertos = Abertos().Where(i => !Essencial(i.Nome)).ToList();
        return abertos.Concat(LerLinhas("excecoes.txt").Where(n => !Essencial(n) && !abertos.Any(i => i.Nome.Equals(n, StringComparison.OrdinalIgnoreCase))).Select(n => new Item { Nome = n, Status = "Fechado" })).ToList();
    }

    // "jogos": os que já estão abertos e precisam continuar.
    public static List<Item> AbertosTurbo(params string[] jogos)
    {
        var excecoes = Excecoes().Concat(ComLancadores(jogos)).ToList();
        return Abertos().Where(i => !excecoes.Contains(i.Nome, StringComparer.OrdinalIgnoreCase)).ToList();
    }

    // Fechar a Steam, por exemplo, derruba o jogo que ela abriu.
    static string[] ComLancadores(string[] jogos)
    {
        return jogos.Length == 0 ? jogos : jogos.Concat(Processos(null).Select(p => p.ProcessName).Where(n => Regex.IsMatch(n, Lancadores, RegexOptions.IgnoreCase))).Distinct().ToArray();
    }

    // ---------- Pontos de restauração ----------

    // O Windows ignora em silêncio um segundo ponto em 24 horas: o limite é suspenso só durante a criação,
    // e o resultado é conferido pela lista.
    const string FuncoesPonto = @"
function ListarPontos($arquivo){
  [IO.File]::WriteAllLines($arquivo,[string[]]@(Get-ComputerRestorePoint | Sort-Object SequenceNumber -Descending | ForEach-Object { '{0}|{1:dd/MM/yyyy HH:mm}|{2}' -f $_.SequenceNumber,$_.ConvertToDateTime($_.CreationTime),$_.Description }))
}
function CriarPonto($nome){
  $k='HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\SystemRestore'; $v='SystemRestorePointCreationFrequency'
  Enable-ComputerRestore -Drive ($env:SystemDrive+'\')
  $antes=@(Get-ComputerRestorePoint | ForEach-Object { $_.SequenceNumber })
  $limite=(Get-ItemProperty $k).$v
  Set-ItemProperty $k $v 0 -Type DWord
  try{ Checkpoint-Computer -Description $nome -RestorePointType MODIFY_SETTINGS }
  finally{ if($null -eq $limite){Remove-ItemProperty $k $v}else{Set-ItemProperty $k $v $limite -Type DWord} }
  if(-not(Get-ComputerRestorePoint | Where-Object { $_.SequenceNumber -notin $antes })){ throw 'ponto nao criado' }
}
function VoltarPonto($numero){
  if(-not(Get-ComputerRestorePoint | Where-Object { $_.SequenceNumber -eq $numero })){ throw 'ponto nao existe mais' }
  Restore-Computer -RestorePoint $numero -Confirm:$false
}
function ApagarPonto($numero){
  Add-Type -Namespace Otimizador -Name Pontos -MemberDefinition '[DllImport(""srclient.dll"")] public static extern int SRRemoveRestorePoint(int numero);'
  [Otimizador.Pontos]::SRRemoveRestorePoint($numero)
}
function ExcluirPontos($numeros){
  foreach($n in $numeros){ [void](ApagarPonto $n) }
  if(Get-ComputerRestorePoint | Where-Object { $_.SequenceNumber -in $numeros }){ throw 'ponto continua' }
}
";

    public static string ComandoListar() { return FuncoesPonto + "ListarPontos " + Aspas(Dados("pontos.txt")); }
    public static string ComandoCriar(string nome) { return FuncoesPonto + "CriarPonto " + Aspas(nome); }
    public static string ComandoVoltar(int numero) { return FuncoesPonto + "VoltarPonto " + numero; }
    public static string ComandoExcluir(IEnumerable<int> numeros) { return FuncoesPonto + "ExcluirPontos @(" + string.Join(",", numeros) + ")"; }

    static void AdminPonto(string erro, params string[] comandos)
    {
        try { ExecutarAdmin(comandos.ToList()); }
        catch (System.ComponentModel.Win32Exception) { throw; } // recusou a janela de administrador
        catch (Exception) { throw new Exception(erro); }
    }

    // O Windows só mostra os pontos ao administrador; esta é a última lista lida.
    public static List<Item> Pontos()
    {
        var itens = LerLinhas("pontos.txt")
            .Select(l => l.Split(new[] { '|' }, 3)).Where(c => c.Length == 3)
            .Select(c => new Item { Nome = c[2], Status = c[0], Detalhe = c[1] }).ToList();
        if (itens.Count == 0) itens.Add(File.Exists(Dados("pontos.txt")) ? new Item { Nome = "Este PC não tem pontos de restauração", Detalhe = "Clique em \"Criar ponto agora\"" }
            : new Item { Nome = "Pontos ainda não lidos", Detalhe = "Clique em \"Buscar pontos\" e aceite a permissão" });
        return itens;
    }

    public static string BuscarPontos()
    {
        AdminPonto("Não consegui ler os pontos de restauração.", ComandoListar());
        return "";
    }

    // Ao abrir a tela: recusar a permissão só deixa a lista anterior.
    public static string BuscarPontosAoAbrir()
    {
        try { return BuscarPontos(); }
        catch (System.ComponentModel.Win32Exception) { return ""; }
    }

    static List<int> Numeros(List<Item> itens) { int n; return itens.Where(i => int.TryParse(i.Status, out n)).Select(i => int.Parse(i.Status)).ToList(); }

    public static string ExcluirPontos(List<Item> itens)
    {
        var numeros = Numeros(itens);
        if (numeros.Count == 0) return "Marque pelo menos um ponto de restauração.";
        AdminPonto("O Windows não excluiu todos os pontos marcados. Veja na lista os que ficaram.", ComandoExcluir(numeros), ComandoListar());
        return numeros.Count == 1 ? "Ponto excluído." : numeros.Count + " pontos excluídos.";
    }

    public static string CriarPonto()
    {
        AdminPonto("O ponto não foi criado. Pode ser bloqueio da empresa ou falta de espaço.",
            ComandoCriar("Otimizador " + DateTime.Now.ToString("dd/MM/yyyy HH:mm")), ComandoListar());
        return "Ponto de restauração criado.";
    }

    public static string VoltarPonto(List<Item> itens)
    {
        int numero;
        if (itens.Count != 1 || !int.TryParse(itens[0].Status, out numero)) return "Marque um único ponto de restauração.";
        AdminPonto("Não deu para voltar a esse ponto. Clique em \"Buscar pontos\" para ver se ele ainda existe.", ComandoVoltar(numero));
        return "Restaurando. O PC vai reiniciar; não desligue.";
    }

    // ---------- Modo turbo ----------

    // Só para (não desativa) os serviços: reiniciar o PC também traz tudo de volta.
    // De fora de propósito: segurança, rede, Wi-Fi, Bluetooth, USB, áudio, backup, acesso remoto e SysMain (cuida da compressão de memória).
    public static readonly string[] Dispensaveis = {
        "WSearch", "DiagTrack", "Spooler", "MapsBroker", "PcaSvc", "TrkWks", "InventorySvc", "whesvc", "WSAIFabricSvc", "WerSvc",
        "SensorService", "RetailDemo", "Fax", "FileSyncHelper", "DbxSvc", "GigabyteUpdateService",
        "DPS", "WdiServiceHost", "WdiSystemHost" // diagnóstico: sem eles, só o solucionador de problemas para
    };

    // Só no modo jogo: atualizações e downloads, que usariam internet e disco durante a partida. O Windows pode religar algum sozinho.
    public static readonly string[] DispensaveisJogo = { "InstallService", "BITS", "DoSvc", "wuauserv", "UsoSvc", "ClickToRunSvc" }; // o último atualiza o Office

    static List<ServiceController> Servicos(IEnumerable<string> nomes, ServiceControllerStatus estado)
    {
        return ServiceController.GetServices().Where(s => nomes.Contains(s.ServiceName, StringComparer.OrdinalIgnoreCase) && s.Status == estado).ToList();
    }

    public static List<string> ServicosTurbo(bool jogo = false)
    {
        // Quem depende de um serviço parado para junto; entra na lista para também ser reativado.
        var excecoes = LerLinhas("excecoes.txt");
        bool bateria = TemBateria; // pode ser tablet ou 2 em 1, em que os sensores giram a tela
        var parar = Dispensaveis.Concat(jogo ? DispensaveisJogo : new string[0]).Where(s => !(s == "SensorService" && bateria) && !(s == "DbxSvc" && excecoes.Contains("Dropbox")) && !(s == "FileSyncHelper" && excecoes.Contains("OneDrive"))
            && !(s == "ClickToRunSvc" && excecoes.Any(e => Regex.IsMatch(e, "^(EXCEL|WINWORD|POWERPNT|OUTLOOK|ONENOTE|MSACCESS)$", RegexOptions.IgnoreCase))));
        return Servicos(parar, ServiceControllerStatus.Running)
            .SelectMany(s => s.DependentServices.Where(d => d.Status == ServiceControllerStatus.Running).Select(d => d.ServiceName).Concat(new[] { s.ServiceName }))
            .Distinct().ToList();
    }

    public static List<string> FecharTodos(List<Item> apps, bool forcar = false, HashSet<int> manter = null)
    {
        return apps.AsParallel().WithDegreeOfParallelism(8).Select(i => Fechar(i.Nome, forcar, manter)).Where(r => r != null).ToList();
    }

    // No turbo e no modo jogo as telas param de se atualizar, para sobrar processador e memória.
    public static bool Economizando { get { return TurboLigado || ModoJogo; } }
    static bool MarcaTurbo { get { return File.Exists(Dados("turbo.txt")); } }

    [DllImport("kernel32.dll")]
    static extern ulong GetTickCount64();

    [DllImport("wtsapi32.dll")]
    static extern bool WTSQuerySessionInformationW(IntPtr servidor, int sessao, int classe, out IntPtr dados, out int bytes);
    [DllImport("wtsapi32.dll")]
    static extern void WTSFreeMemory(IntPtr dados);

    // Quando você entrou no Windows. Cada vez que o PC é ligado, começa de novo.
    public static readonly DateTime EntrouEm = LerEntrada();
    static DateTime LerEntrada()
    {
        IntPtr p;
        int bytes;
        if (!WTSQuerySessionInformationW(IntPtr.Zero, -1, 24, out p, out bytes)) return DateTime.MinValue; // 24 = WTSSessionInfo
        try { return bytes >= 208 && Marshal.ReadInt64(p, 200) > 0 ? DateTime.FromFileTime(Marshal.ReadInt64(p, 200)) : DateTime.MinValue; }
        finally { WTSFreeMemory(p); }
    }

    // Desde a última vez que o Windows começou do zero. Com a Inicialização Rápida, desligar e ligar o PC não zera esta conta nem religa os serviços; só "Reiniciar".
    public static TimeSpan SemReiniciar { get { return TimeSpan.FromMilliseconds(GetTickCount64()); } }
    static bool SemReinicio { get { return File.GetLastWriteTime(Dados("turbo.txt")) > DateTime.Now - SemReiniciar; } }

    // Desligar o PC ou sair do Windows encerra o turbo, mesmo que o arquivo tenha ficado.
    public static bool TurboLigado { get { return MarcaTurbo && SemReinicio && File.GetLastWriteTime(Dados("turbo.txt")) > EntrouEm; } }
    public static bool SobrouTurbo { get { return MarcaTurbo && !TurboLigado; } }

    // O turbo já acabou quando o PC foi desligado: devolve a energia e as animações e, se você quiser, religa os serviços que ficaram parados.
    public static string ArrumarSobra(bool religar)
    {
        var parados = ParadosPeloTurbo();
        DesligarTurbo(religar);
        return !religar || parados.Count == 0 ? "" : Servicos(parados, ServiceControllerStatus.Stopped).Count == 0 ? "Serviços religados." : "Algum serviço não voltou agora. Ele volta quando você usar \"Reiniciar\" no Windows.";
    }

    // Serviços que o turbo parou e ainda não voltaram, menos os que você desativou de vez.
    // Depois de reiniciar do zero, parado é o estado normal de alguns, e religar só pediria administrador à toa.
    public static List<string> ParadosPeloTurbo()
    {
        return SemReinicio ? Servicos(LerLinhas("turbo.txt").Skip(2), ServiceControllerStatus.Stopped).Where(s => s.StartType != ServiceStartMode.Disabled).Select(s => s.ServiceName).ToList() : new List<string>();
    }

    // Pode ser chamado com o turbo já ligado; o estado original guardado na primeira vez é mantido.
    // "forcar": modo jogo. Apagar temporários e esvaziar a RAM ficaram de fora: não aumentam o FPS, e esvaziar a RAM causa travadas logo depois.
    public static string LigarTurbo(List<Item> apps, bool forcar = false, params string[] jogos)
    {
        bool primeira = !TurboLigado;
        if (primeira) Apagar(Fechados);
        // Com o turbo já ligado, o modo jogo ainda para os serviços dele e os que o Windows religou.
        var servicos = primeira || forcar ? ServicosTurbo(forcar) : new List<string>();
        bool parar = primeira || servicos.Count > 0;
        var animacoes = Animacoes();
        var avisos = new List<string>();

        if (parar)
        {
            // Primeiro o que pede administrador: se for recusado, nada foi fechado ainda.
            // O estado é salvo antes, para dar para reativar mesmo se algo falhar no meio.
            string arquivo = Dados("turbo.txt");
            var salvo = LerLinhas("turbo.txt");
            DateTime data = File.GetLastWriteTime(arquivo);
            string esquema;
            Executar("powercfg.exe", "/getactivescheme", out esquema);
            var original = salvo.Length >= 2 ? salvo : new[] { Regex.Match(esquema, "[0-9a-fA-F-]{36}").Value, animacoes.Status };
            SalvarLinhas("turbo.txt", original.Concat(servicos.Except(original)));
            try { if (primeira || !GuardaAtiva) ExecutarAdmin(servicos.Select(s => "Stop-Service " + Aspas(s) + " -Force -NoWait -ErrorAction SilentlyContinue").Concat(new[] { AbrirGuarda() }).ToList()); }
            catch (System.ComponentModel.Win32Exception)
            {
                // Volta também o conteúdo: a guarda pararia os serviços que você acabou de recusar.
                if (salvo.Length >= 2) { SalvarLinhas("turbo.txt", salvo); File.SetLastWriteTime(arquivo, data); } else Apagar("turbo.txt");
                throw;
            }
            catch (Exception) { avisos.Add("O Windows recusou parar algum serviço."); }
        }

        try { LigarDesempenhoMaximo(); } catch (Exception e) { avisos.Add(e.Message); }
        if (animacoes.Ativo) animacoes.Direto(false);
        avisos.AddRange(FecharTodos(apps, forcar, ComAuxiliares(Excecoes().Concat(ComLancadores(jogos)).ToArray())));
        // O que ficou com janela está perguntando se deve salvar: você decidiu manter, então não insiste.
        LembrarFechados(apps.Select(i => i.Nome).Where(n => !Processos(n).Any(p => p.MainWindowHandle != IntPtr.Zero)));

        for (int i = 0; i < 20 && Servicos(servicos, ServiceControllerStatus.Stopped).Count < servicos.Count; i++) Thread.Sleep(250);
        avisos.Insert(0, "Modo turbo ligado." + (parar ? " Serviços parados: " + Servicos(servicos, ServiceControllerStatus.Stopped).Count + " de " + servicos.Count + "." : ""));
        return string.Join("\n", avisos);
    }

    public static string DesligarTurbo() { return DesligarTurbo(true); }
    static string DesligarTurbo(bool religar)
    {
        var linhas = LerLinhas("turbo.txt");
        var avisos = new List<string>();
        var servicos = religar ? ParadosPeloTurbo() : new List<string>();
        bool guarda = servicos.Count > 0 && GuardaAtiva;
        if (!guarda)
        {
            // Recusar o administrador cancela; qualquer outra falha vira aviso, senão o turbo nunca mais desligaria.
            try { ExecutarAdmin(servicos.Select(s => "Start-Service " + Aspas(s)).ToList()); }
            catch (System.ComponentModel.Win32Exception) { throw; }
            catch (Exception) { avisos.Add("Algum serviço não voltou agora; ele volta ao reiniciar o PC."); }
        }
        // O arquivo só sai depois do que depende dele: se o programa cair no meio, dá para encerrar de novo.
        Guid plano;
        try { if (linhas.Length > 0 && Guid.TryParse(linhas[0], out plano)) DefinirEnergia(linhas[0]); } catch (Exception e) { avisos.Add(e.Message); }
        if (linhas.Length > 1 && linhas[1] == "Ativo") Animacoes().Direto(true);
        RestaurarPrioridades();
        Apagar("turbo.txt");
        Apagar(Fechados);
        if (guarda)
        {
            // Ela já tem permissão: sem o arquivo, religa tudo e sai.
            for (int i = 0; i < 120 && GuardaAtiva; i++) Thread.Sleep(250);
            if (Servicos(servicos, ServiceControllerStatus.Stopped).Count > 0) avisos.Add("Algum serviço não voltou agora; ele volta ao reiniciar o PC.");
        }
        avisos.Insert(0, "Modo Turbo encerrado. " + (avisos.Count == 0 ? "Serviços, energia e animações voltaram ao que eram. " : "") + "Abra seus programas quando precisar.");
        return string.Join("\n", avisos);
    }

    [DllImport("powrprof.dll")]
    static extern int PowerSetActiveScheme(IntPtr raiz, ref Guid plano);

    static void DevolverEnergia(string[] linhas) { Guid plano; if (linhas.Length > 0 && Guid.TryParse(linhas[0], out plano)) PowerSetActiveScheme(IntPtr.Zero, ref plano); }

    // O PC está desligando com o turbo ligado: energia e animações já ficam como eram, sem esperar o programa ser aberto de novo.
    // Direto no Windows, porque nesta hora ele não deixa mais abrir o powercfg. Os serviços ficam com a guarda.
    public static void DevolverAoDesligar()
    {
        var linhas = LerLinhas("turbo.txt");
        if (linhas.Length < 2) return;
        DevolverEnergia(linhas);
        if (linhas[1] == "Ativo") Animacoes().Direto(true);
        SalvarLinhas("turbo.txt", new[] { "", "Desativado" }.Concat(linhas.Skip(2))); // já voltaram: da próxima vez, só os serviços interessam
    }

    // ---------- O que tenta voltar ----------

    const string Fechados = "fechados.txt"; // nomes do que estava aberto e o turbo fechou; em arquivo, para valer também se o Otimizador for reaberto

    static void LembrarFechados(IEnumerable<string> nomes) { SalvarLinhas(Fechados, LerLinhas(Fechados).Union(nomes, StringComparer.OrdinalIgnoreCase)); }

    // Abrem programas a pedido de outros; não dizem de quem o programa é.
    const string Intermediarios = @"^(explorer|svchost|services|sihost|taskhostw|taskeng|userinit|winlogon|dllhost|RuntimeBroker|wininit)$|updat";

    // Os jogos da sua lista, pelo programa que o atalho abre.
    static HashSet<string> NomesDosJogos()
    {
        var nomes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string arquivo in Jogos()) nomes.UnionWith(NomesDoJogo(arquivo));
        return nomes;
    }

    static HashSet<string> NomesDoJogo(string arquivo)
    {
        var nomes = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Path.GetFileNameWithoutExtension(arquivo) };
        if (!arquivo.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) || !File.Exists(arquivo)) return nomes;
        try
        {
            var atalho = LerAtalho(arquivo);
            nomes.Add(Path.GetFileNameWithoutExtension(atalho[0]));
            foreach (Match m in Regex.Matches(atalho[1], @"([^\\/""=\s]+)\.exe", RegexOptions.IgnoreCase)) nomes.Add(m.Groups[1].Value);
        }
        catch (Exception) { } // atalho estragado
        return nomes;
    }

    // Só o que estava aberto antes e voltou. Fica de fora: exceções, jogos, launchers, Java (Minecraft) e tudo o que foi aberto
    // por um programa que não estava na lista, porque pode ser parte do jogo.
    public static List<int> Reabertos()
    {
        var fechados = new HashSet<string>(LerLinhas(Fechados).Where(n => ModoJogo || !PartesDoExplorer.Contains(n)), StringComparer.OrdinalIgnoreCase);
        var foto = FotoProcessos();
        Func<EntradaProcesso, string> nome = e => Path.GetFileNameWithoutExtension(e.Exe);
        if (!foto.Any(e => fechados.Contains(nome(e)))) return new List<int>();

        fechados.ExceptWith(Excecoes());
        fechados.ExceptWith(NomesDosJogos());
        fechados.RemoveWhere(n => Regex.IsMatch(n, Lancadores + "|^javaw?$", RegexOptions.IgnoreCase));
        var porId = foto.GroupBy(e => e.Id).ToDictionary(g => g.Key, g => g.First());
        int sessao = Process.GetCurrentProcess().SessionId;
        Func<EntradaProcesso, bool> deOutro = e =>
        {
            for (int i = 0; i < 20; i++)
            {
                EntradaProcesso pai;
                if (!porId.TryGetValue(e.Pai, out pai) || !AbertoAntes(pai.Id, e.Id)) return false; // quem abriu já saiu
                if (!fechados.Contains(nome(pai))) { if (Regex.IsMatch(nome(pai), Intermediarios, RegexOptions.IgnoreCase)) return false; return true; }
                e = pai;
            }
            return true;
        };
        return foto.Where(e => fechados.Contains(nome(e)) && !resistiram.Contains(e.Id) && !deOutro(e)).Select(e => e.Id)
            .Where(id => { try { using (var p = Process.GetProcessById(id)) return p.SessionId == sessao; } catch (Exception) { return false; } }).ToList();
    }

    // O Windows reaproveita números: um "pai" mais novo que o filho é outro programa.
    static bool AbertoAntes(int pai, int filho)
    {
        try { using (var a = Process.GetProcessById(pai)) using (var b = Process.GetProcessById(filho)) return a.StartTime <= b.StartTime; }
        catch (Exception) { return true; } // protegido: na dúvida, não fecha
    }

    static readonly HashSet<int> resistiram = new HashSet<int>(); // pediu para salvar ou não deixou fechar: não insiste
    static readonly Dictionary<string, KeyValuePair<int, DateTime>> voltas = new Dictionary<string, KeyValuePair<int, DateTime>>();

    // Quem volta sem parar gastaria mais sendo fechado do que aberto: depois de 5 vezes seguidas, só perde a prioridade.
    public static bool Insiste(string nome, DateTime agora)
    {
        KeyValuePair<int, DateTime> v;
        voltas.TryGetValue(nome, out v);
        int n = (agora - v.Value).TotalSeconds < 60 ? v.Key + 1 : 1;
        voltas[nome] = new KeyValuePair<int, DateTime>(n, agora);
        return n > 5;
    }

    public static void FecharReabertos()
    {
        foreach (var grupo in Reabertos().Select(id => { try { return Process.GetProcessById(id); } catch (ArgumentException) { return null; } }).Where(p => p != null).GroupBy(p => p.ProcessName).ToList())
        {
            var ids = new HashSet<int>(grupo.Select(p => p.Id));
            if (Insiste(grupo.Key, DateTime.Now)) { if (ModoJogo) foreach (var p in grupo) Priorizar(p, "outro"); }
            else
            {
                Fechar(grupo.Key, ModoJogo, null, ids);
                resistiram.UnionWith(Processos(grupo.Key).Select(p => p.Id).Where(ids.Contains));
            }
            foreach (var p in grupo) p.Dispose();
        }
    }

    static int vigiando;
    static DateTime vigiadoEm;

    // Fora da tela, para não travar a janela enquanto um programa fecha.
    public static void VigiarReabertos()
    {
        if (!TurboLigado || (DateTime.Now - vigiadoEm).TotalSeconds < 10 || Interlocked.Exchange(ref vigiando, 1) == 1) return;
        vigiadoEm = DateTime.Now;
        ThreadPool.QueueUserWorkItem(x => { try { FecharReabertos(); } catch (Exception) { } finally { vigiando = 0; } }); // tenta de novo na próxima volta
    }

    // ---------- Guarda dos serviços ----------

    const string NomeGuarda = "Local\\OtimizadorServicos";

    public static bool GuardaAtiva
    {
        get
        {
            Mutex m;
            try { if (!Mutex.TryOpenExisting(NomeGuarda, out m)) return false; m.Dispose(); }
            catch (UnauthorizedAccessException) { } // existe, mas é do administrador
            return true;
        }
    }

    // Aberta junto com a única permissão pedida ao ligar o turbo. A pasta vai junto porque o administrador pode ser outra conta.
    static string AbrirGuarda()
    {
        PrepararFps(); // criada antes por quem não é administrador; criada pela guarda, o Otimizador não poderia ler
        return "Start-Process -WindowStyle Hidden -FilePath " + Aspas(System.Windows.Forms.Application.ExecutablePath) + " -ArgumentList " + Aspas("--servicos \"" + Pasta + "\"");
    }

    // Roda como administrador e o arquivo é do usuário: só aceita os serviços da lista fixa e os que dependem deles.
    public static List<string> Permitidos(IEnumerable<string> nomes)
    {
        var fixos = Dispensaveis.Concat(DispensaveisJogo).ToList();
        var todos = ServiceController.GetServices().Where(s => fixos.Contains(s.ServiceName, StringComparer.OrdinalIgnoreCase)).SelectMany(s => s.DependentServices.Select(d => d.ServiceName)).Concat(fixos).ToList();
        return nomes.Where(n => todos.Contains(n, StringComparer.OrdinalIgnoreCase)).ToList();
    }

    // Atualizadores do Edge, Chrome e Brave: acordam por tarefa agendada e baixariam arquivos no meio da partida.
    // Só são encerrados; a tarefa continua ligada e tenta de novo mais tarde, então nada fica desativado se a energia cair.
    public static bool Atualizador(string caminho) { return Regex.IsMatch(caminho, @"\\(Microsoft\\EdgeUpdate|BraveSoftware\\Update|Google\\(GoogleUpdater|Update))\\(.+\\)?(MicrosoftEdgeUpdate|BraveUpdate|GoogleUpdate|updater)\.exe$", RegexOptions.IgnoreCase); }

    static void PararAtualizadores()
    {
        foreach (var e in FotoProcessos().Where(e => Regex.IsMatch(e.Exe, "updat", RegexOptions.IgnoreCase) && Atualizador(CaminhoAberto(e.Id))))
            try { using (var p = Process.GetProcessById(e.Id)) p.Kill(); } catch (Exception) { } // já saiu
    }

    // Para de novo o que o Windows religar. Ao encerrar o turbo, religa tudo e sai.
    public static void GuardarServicos(string pasta)
    {
        bool unico;
        using (new Mutex(true, NomeGuarda, out unico))
        {
            if (!unico) return;
            Pasta = pasta;
            Enxugar();
            // Ao sair do Windows, religa antes de fechar: com a Inicialização Rápida, os serviços continuariam parados no dia seguinte.
            bool saindo = false, mediu = false;
            var fim = new ManualResetEvent(false);
            // A energia também, para o caso de o Otimizador ter sido fechado com o turbo ligado.
            Microsoft.Win32.SessionEndingEventHandler aoSair = (s, e) => { saindo = true; try { DevolverEnergia(LerLinhas("turbo.txt")); } catch (Exception) { } fim.WaitOne(4000); };
            System.Threading.Tasks.Task.Run(() => Microsoft.Win32.SystemEvents.SessionEnding += aoSair).Wait(); // fora desta linha, que não recebe mensagens do Windows
            var nomes = new List<string>();
            var lida = DateTime.MinValue;
            for (int i = 0; MarcaTurbo && !saindo; i++)
            {
                try
                {
                    var data = File.GetLastWriteTime(Dados("turbo.txt"));
                    if (data != lida || i % 15 == 0) // na hora se o modo jogo pediu mais serviços
                    {
                        var linhas = LerLinhas("turbo.txt");
                        if (linhas.Length >= 2) { nomes = Permitidos(linhas.Skip(2)); lida = data; }
                        foreach (var s in Servicos(nomes, ServiceControllerStatus.Running)) try { s.Stop(); } catch (Exception) { } // recusou: tenta na próxima
                        if (ModoJogo) PararAtualizadores();
                    }
                }
                catch (Exception) { } // arquivo sendo gravado agora
                // O medidor de FPS precisa de administrador, que a guarda já tem. Uma vez por turbo: se for desligado em "Monitoramento", continua desligado.
                if (!mediu && ModoJogo) { mediu = true; try { if (!FpsAtivo) AbrirMedidor(); } catch (Exception) { } }
                Thread.Sleep(1000);
            }
            foreach (var s in Servicos(nomes, ServiceControllerStatus.StopPending)) try { s.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(5)); } catch (Exception) { }
            foreach (var s in Servicos(nomes, ServiceControllerStatus.Stopped).Where(s => s.StartType != ServiceStartMode.Disabled)) try { s.Start(); } catch (Exception) { } // o Otimizador confere e avisa
            fim.Set();
            Microsoft.Win32.SystemEvents.SessionEnding -= aoSair;
        }
    }
}

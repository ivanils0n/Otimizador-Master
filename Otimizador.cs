// Compilar (PowerShell, nesta pasta):
// & "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /optimize+ /codepage:65001 /target:winexe /win32icon:Otimizador.ico /r:System.IO.Compression.dll /out:Otimizador.exe Otimizador.cs Extras.cs Turbo.cs Jogo.cs Prioridade.cs Geral.cs Monitor.cs Temperatura.cs Vigia.cs Tela.cs Resultado.cs
// O programa roda como usuário comum; só o que muda o Windows inteiro pede administrador,
// porque elevar tudo com outra conta alteraria o perfil errado.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

class Item
{
    public string Nome, Status = "", Detalhe = "", Extra = "", Chave;
    public string Exe, Uso;           // programa que o item abre e quanto ele pesa agora
    public string Ligar, Desligar;    // comandos de administrador
    public Action<bool> Direto;       // liga ou desliga sem administrador
    public Func<string> Acao;         // ação única; devolve a mensagem para o usuário
    public string Comando, Programa;  // limpeza; Programa precisa estar fechado
    public bool Admin, Reiniciar;
    public Action Copiar, Apagar;     // guarda uma cópia; remove sem administrador
    public string Remover, Trava, SemDesligar; // comando que remove; por que não mexer; por que só dá para remover
    public List<string[]> Valores;    // política: chave, valor e dado no registro
    public string Aviso, Exame;       // situação e explicação da linha
    public bool Ativo { get { return Status == "Ativo"; } }
}

static partial class Sistema
{
    const string Base = @"Software\Microsoft\Windows\CurrentVersion";
    const string Loja = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData";
    const string Equilibrado = "381b4222-f694-41f0-9685-ff5bb260df2e";

    // Componentes de que outros apps dependem: nem aparecem na lista de desinstalação.
    const string Protegidos = @"WindowsStore|StorePurchaseApp|DesktopAppInstaller|Winget|WinAppRuntime|Extension|LanguageExperiencePack|SecHealthUI|CompatibilityEnhancements|MicrosoftEdge|OneDriveSync|OfficePushNotification|Office\.ActionsServer|WindowsAppRuntime|^aimgr$"
        // Painéis de vídeo, som e touchpad que vêm com o driver em outros PCs.
        + @"|NVIDIAControlPanel|IntelGraphics|GraphicsExperience|AMDRadeon|Realtek|Dolby|\.DTS|Nahimic|Waves|Synaptics|ELANMicro|TrackPad";
    const string Sugeridos = @"549981C3F5F10|BingNews|BingWeather|BingSearch|SolitaireCollection|GetHelp|Getstarted|FeedbackHub|Clipchamp|DevHome|Xbox|GamingApp|ZuneVideo|WindowsMaps|MixedReality|3DViewer|SkypeApp|People$|CandyCrush";

    // ---------- Versão do Windows ----------

    static string Versao(string valor) { return Convert.ToString(LerMaquina(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", valor)); }

    public static readonly int Build = int.Parse("0" + Versao("CurrentBuildNumber"));
    public static readonly string Edicao = Versao("EditionID");

    // Pelo número da versão: no registro, o Windows 11 ainda se chama "Windows 10".
    public static string NomeWindows(int build, string edicao, string versao)
    {
        string numero = build >= 22000 ? "11" : build >= 10240 ? "10" : "antigo";
        return ("Windows " + numero + " " + (edicao.StartsWith("Core") ? "Home" : edicao == "Professional" ? "Pro" : edicao) + " " + versao).Trim();
    }

    public static string EsteWindows { get { return NomeWindows(Build, Edicao, Versao("DisplayVersion") != "" ? Versao("DisplayVersion") : Versao("ReleaseId")); } }

    // 17763 é o Windows 10 versão 1809, o primeiro com tudo o que o programa usa.
    public static bool Compativel(int build, string tipo) { return build >= 17763 && tipo == "Client"; }
    public static bool EsteCompativel { get { return Compativel(Build, Versao("InstallationType")); } }

    // ---------- Aplicativos abertos ----------

    static List<Process> Processos(string nome)
    {
        int sessao = Process.GetCurrentProcess().SessionId;
        return (nome == null ? Process.GetProcesses() : Process.GetProcessesByName(nome))
            .Where(p => p.SessionId == sessao).ToList();
    }

    static readonly string PastaWindows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern bool QueryFullProcessImageNameW(IntPtr processo, int opcoes, StringBuilder caminho, ref int tamanho);

    [DllImport("kernel32.dll")]
    static extern bool K32EnumProcessModules(IntPtr processo, out IntPtr modulo, int bytes, out int necessarios);

    // null se protegido, de administrador ou já encerrado. Bem mais rápido que MainModule, que lista todos os módulos.
    public static string Caminho(Process p)
    {
        var caminho = new StringBuilder(1024);
        int tamanho = caminho.Capacity, bytes;
        IntPtr modulo;
        // Antivírus deixa ler o caminho, mas não os módulos: é assim que ele fica fora da lista de programas a fechar.
        try { return K32EnumProcessModules(p.Handle, out modulo, IntPtr.Size, out bytes) && QueryFullProcessImageNameW(p.Handle, 0, caminho, ref tamanho) ? caminho.ToString() : null; } catch { return null; }
    }

    // Programa do usuário que dá para fechar ou priorizar: nem do Windows, nem protegido, nem o próprio Otimizador
    // (pelo nome, para incluir o vigia do modo jogo).
    static bool DoUsuario(Process p)
    {
        if (p.ProcessName == EsteNome) return false;
        string exe = Caminho(p);
        return exe != null && !exe.StartsWith(PastaWindows + "\\", StringComparison.OrdinalIgnoreCase);
    }
    public static readonly string EsteNome = Process.GetCurrentProcess().ProcessName;

    static TimeSpan Cpu(Process p)
    {
        try { return p.TotalProcessorTime; } catch { return TimeSpan.Zero; } // protegido ou já encerrado
    }

    public static List<Item> Abertos()
    {
        var antes = Processos(null).Where(DoUsuario).Select(p => new { P = p, Cpu = Cpu(p) }).ToList();
        // Só a memória de cada um, como no Gerenciador de Tarefas: a compartilhada seria contada várias vezes em programas de muitos processos.
        var memoria = LerAbertos().ToDictionary(a => a.Id, a => a.Memoria);
        Func<Process, long> ram = p => { long m; return memoria.TryGetValue(p.Id, out m) ? m : p.WorkingSet64; };
        var relogio = Stopwatch.StartNew();
        Thread.Sleep(1000);
        double maximo = relogio.Elapsed.TotalMilliseconds * Environment.ProcessorCount;
        var itens = antes
            .Select(x => new { x.P, Uso = Math.Max(0, (Cpu(x.P) - x.Cpu).TotalMilliseconds) * 100 / maximo })
            .GroupBy(x => x.P.ProcessName)
            .Select(g => new { g.Key, Uso = g.Sum(x => x.Uso), MB = g.Sum(x => ram(x.P)) >> 20, Janela = g.Any(x => x.P.MainWindowHandle != IntPtr.Zero) })
            .OrderByDescending(x => x.MB)
            .Select(x => new Item { Nome = x.Key, Status = x.MB + " MB", Detalhe = x.Uso.ToString("N1") + "%", Extra = x.Janela ? "Janela aberta" : "Segundo plano" })
            .ToList();
        foreach (var x in antes) x.P.Dispose(); // relido a cada 5 segundos: sem isso, acumularia recursos do Windows
        return itens;
    }

    // Devolve null se fechou, ou o motivo de não ter fechado.
    public static string Fechar(string nome, bool forcar = false, HashSet<int> manter = null, HashSet<int> apenas = null)
    {
        Func<List<Process>> alvos = () => Processos(nome).Where(p => (manter == null || !manter.Contains(p.Id)) && (apenas == null || apenas.Contains(p.Id))).ToList();
        var comJanela = alvos().Where(p => p.MainWindowHandle != IntPtr.Zero).ToList();
        if (comJanela.Count > 0)
        {
            foreach (var p in comJanela) try { p.CloseMainWindow(); } catch (InvalidOperationException) { }
            for (int i = 0; i < 20 && alvos().Count > 0; i++) Thread.Sleep(250);
            // Janela que resistiu pode estar perguntando se deve salvar: não forçar.
            if (!forcar && alvos().Any(p => p.MainWindowHandle != IntPtr.Zero))
                return nome + ": continua aberto. Veja se pede para salvar.";
        }
        foreach (var p in alvos()) try { p.Kill(); } catch { } // conferido logo abaixo
        Thread.Sleep(500);
        return alvos().Count > 0 ? nome + ": não fechou ou reabriu sozinho." : null;
    }

    // ---------- Registro do usuário ----------

    static object Ler(string chave, string valor)
    {
        using (var k = Registry.CurrentUser.OpenSubKey(chave)) return k == null ? null : k.GetValue(valor);
    }

    static void Gravar(string chave, string valor, object dado, RegistryValueKind tipo)
    {
        using (var k = Registry.CurrentUser.CreateSubKey(chave)) k.SetValue(valor, dado, tipo);
    }

    // ---------- Desinstalar ----------

    static int Executar(string exe, string args, out string saida)
    {
        var info = new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8 };
        using (var p = Process.Start(info))
        {
            saida = p.StandardOutput.ReadToEnd().Trim();
            p.WaitForExit();
            return p.ExitCode;
        }
    }

    static string Codificar(string comando)
    {
        return "-NoProfile -NonInteractive -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(comando));
    }

    static void PowerShell(string comando, out string saida)
    {
        string script = "[Console]::OutputEncoding=[Text.Encoding]::UTF8; $ProgressPreference='SilentlyContinue'; $ErrorActionPreference='Stop'; try { " + comando + " } catch { $_.Exception.Message; exit 1 }";
        if (Executar("powershell.exe", Codificar(script), out saida) != 0) throw new Exception(saida);
    }

    public static List<Item> Apps()
    {
        string saida;
        PowerShell("Get-AppxPackage | Where-Object { -not $_.IsFramework -and -not $_.NonRemovable -and $_.SignatureKind -ne 'System' } | ForEach-Object { $_.Name + '|' + $_.PackageFullName }", out saida);
        var apps = saida.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Split('|'))
            .Where(c => c.Length == 2 && !Regex.IsMatch(c[0], Protegidos))
            .Select(c => new Item { Nome = c[0], Status = Regex.IsMatch(c[0], Sugeridos) ? "Pode remover" : "", Detalhe = c[1] })
            .OrderByDescending(i => i.Status).ThenBy(i => i.Nome).ToList();

        // Edge e Cortana ficam no topo e aparecem mesmo se já foram removidos.
        var cortana = apps.FirstOrDefault(i => i.Nome == "Microsoft.549981C3F5F10");
        if (cortana != null) { apps.Remove(cortana); cortana.Nome = "Cortana"; }
        apps.Insert(0, cortana ?? NaoInstalado("Cortana"));
        apps.Insert(0, InstaladorEdge() == null ? NaoInstalado("Microsoft Edge") : new Item
        {
            Nome = "Microsoft Edge", Status = "Com cuidado", Detalhe = "Programa; o WebView2, usado por outros apps, é mantido", Acao = DesinstalarEdge,
            Extra = "tenha outro navegador. Widgets podem falhar e uma atualização pode trazê-lo de volta. Favoritos e senhas ficam no PC"
        });
        apps.InsertRange(2, new[] {
            Programas(RegistryHive.LocalMachine, RegistryView.Registry64, Base + @"\Uninstall"),
            Programas(RegistryHive.LocalMachine, RegistryView.Registry32, Base + @"\Uninstall"),
            Programas(RegistryHive.CurrentUser, RegistryView.Default, Base + @"\Uninstall")
        }.SelectMany(p => p).OrderBy(i => i.Nome));
        return apps;
    }

    // Programas comuns, com as mesmas regras da tela de aplicativos do Windows para o que fica escondido.
    public static List<Item> Programas(RegistryHive raiz, RegistryView visao, string chave)
    {
        var itens = new List<Item>();
        using (var b = RegistryKey.OpenBaseKey(raiz, visao))
        using (var lista = b.OpenSubKey(chave))
            foreach (var sub in lista == null ? new string[0] : lista.GetSubKeyNames())
                using (var k = lista.OpenSubKey(sub))
                {
                    if (k == null) continue; // removido durante a leitura
                    Func<string, string> ler = v => Convert.ToString(k.GetValue(v)).Trim();
                    string nome = ler("DisplayName"), comando = ler("UninstallString"), caminho = chave + "\\" + sub;
                    if (nome == "" || comando == "" || ler("SystemComponent") == "1" || ler("NoRemove") == "1" || ler("ParentKeyName") != "" || nome.StartsWith("Microsoft Edge")) continue; // o Edge tem linha própria
                    bool cuidado = Essencial(nome) || Regex.IsMatch(nome, @"driver|chipset|redistributable|runtime|\.NET|PawnIO|Compatibility Fix", RegexOptions.IgnoreCase);
                    long kb;
                    long.TryParse(ler("EstimatedSize"), out kb);
                    itens.Add(new Item
                    {
                        Nome = nome, Chave = raiz + "|" + visao + "|" + sub, Status = cuidado ? "Com cuidado" : "",
                        Detalhe = string.Join(", ", new[] { "Programa", ler("Publisher"), kb >= 1024 ? (kb >> 10) + " MB" : "" }.Where(t => t != "")),
                        Extra = cuidado ? "o PC ou outros programas podem depender dele" : "",
                        Acao = () => DesinstalarPrograma(nome, comando, () =>
                        {
                            using (var b2 = RegistryKey.OpenBaseKey(raiz, visao))
                            using (var k2 = b2.OpenSubKey(caminho)) return k2 != null;
                        })
                    });
                }
        return itens;
    }

    // Programa e parâmetros do desinstalador. O MSI muitas vezes registra /I, que abre "alterar ou reparar"; /X remove.
    public static string[] LinhaDesinstalar(string comando)
    {
        var l = SepararLinha(comando);
        if (Regex.IsMatch(l[0], @"(^|\\)msiexec(\.exe)?$", RegexOptions.IgnoreCase)) l[1] = Regex.Replace(l[1], @"^/I\s*(?=\{)", "/X", RegexOptions.IgnoreCase);
        return l;
    }

    // Abre o desinstalador do próprio programa e espera, porque dois ao mesmo tempo se atrapalham.
    static string DesinstalarPrograma(string nome, string comando, Func<bool> instalado)
    {
        if (!instalado()) return null;
        var linha = LinhaDesinstalar(comando);
        using (var p = Process.Start(new ProcessStartInfo(linha[0], linha[1]) { UseShellExecute = true })) // pelo Windows, que pede administrador se o desinstalador precisar
        {
            if (linha[1].Contains("://")) return nome + ": termine na janela que abriu."; // jogo de loja (Steam): quem remove é a loja, que continua aberta
            // Muitos se copiam para a pasta temporária e encerram: vale o conjunto de processos, não só o primeiro.
            // shortcut: espera até 10 minutos; se um desinstalador demorar mais, a lista volta a ficar livre com ele aberto.
            var ids = new HashSet<int>();
            if (p != null) ids.Add(p.Id);
            for (var relogio = Stopwatch.StartNew(); instalado() && relogio.Elapsed.TotalMinutes < 10; Thread.Sleep(500))
            {
                ids = ComAuxiliares(ids);
                if (!FotoProcessos().Any(e => ids.Contains(e.Id))) break;
            }
        }
        for (int i = 0; i < 6 && instalado(); i++) Thread.Sleep(500); // o registro pode sair logo depois da janela
        return instalado() ? nome + ": continua instalado. Você cancelou ou o desinstalador ainda está aberto." : null;
    }

    static Item NaoInstalado(string nome) { return new Item { Nome = nome, Status = "Não instalado", Detalhe = "Nada a fazer", Acao = () => nome + ": não está instalado neste Windows." }; }

    // Desinstalador do próprio Edge, ou null se ele não está instalado.
    static string InstaladorEdge()
    {
        var m = Regex.Match(Convert.ToString(LerMaquina(@"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\Microsoft Edge", "UninstallString")), "^\"([^\"]+\\\\setup\\.exe)\"", RegexOptions.IgnoreCase);
        return m.Success && File.Exists(m.Groups[1].Value) ? m.Groups[1].Value : null;
    }

    // Fora da Europa, o desinstalador do Edge só funciona se existir o arquivo do Edge antigo: cria um vazio e o apaga no fim.
    // shortcut: método não documentado pela Microsoft, que pode bloqueá-lo; por isso o resultado é conferido depois.
    public static string ComandoEdge(string instalador, string pastaApps)
    {
        return "$pasta=" + Aspas(Path.Combine(pastaApps, "Microsoft.MicrosoftEdge_8wekyb3d8bbwe")) + "; $falso=Join-Path $pasta 'MicrosoftEdge.exe'; $haviaPasta=Test-Path -LiteralPath $pasta; $havia=Test-Path -LiteralPath $falso; "
            + "try{ if(-not $havia){ New-Item $falso -ItemType File -Force | Out-Null }; Start-Process " + Aspas(instalador) + " '--uninstall --msedge --channel=stable --system-level --force-uninstall' -Wait } "
            + "finally{ if(-not $havia){ try{ [IO.File]::Delete($falso); if(-not $haviaPasta){ [IO.Directory]::Delete($pasta) } }catch{} } }";
    }

    static string DesinstalarEdge()
    {
        string aberto = Fechar("msedge");
        if (aberto != null) return aberto;
        ExecutarAdmin(new List<string> { ComandoEdge(InstaladorEdge(), Path.Combine(PastaWindows, "SystemApps")) });
        return InstaladorEdge() == null ? null : "Microsoft Edge: continua instalado. O Windows pode ter bloqueado.";
    }

    public static string Desinstalar(Item i)
    {
        string saida;
        try
        {
            if (i.Acao != null) return i.Acao();
            PowerShell("Remove-AppxPackage -Package '" + i.Detalhe.Replace("'", "''") + "'", out saida);
            return null;
        }
        catch (Exception e) { return i.Nome + ": " + e.Message; }
    }

    // ---------- Recursos do Windows ----------

    // null se o serviço não existe neste Windows.
    static bool? ServicoAtivo(string servico)
    {
        var s = ServiceController.GetServices().FirstOrDefault(x => x.ServiceName.Equals(servico, StringComparison.OrdinalIgnoreCase));
        return s == null ? (bool?)null : s.StartType != ServiceStartMode.Disabled;
    }

    static Item Servico(string nome, string servico, string padrao, string obs, string ganho = "")
    {
        bool? ativo = ServicoAtivo(servico);
        return ativo == null ? null : new Item
        {
            Nome = nome, Detalhe = ganho, Extra = obs, Status = ativo.Value ? "Ativo" : "Desativado",
            Desligar = "Set-Service " + servico + " -StartupType Disabled; Stop-Service " + servico + " -Force",
            Ligar = "Set-Service " + servico + " -StartupType " + padrao
        };
    }

    // "outro": "chave|valor" que precisa mudar junto.
    public static Item Registro(string nome, string chave, string valor, string ganho, string obs, string outro = null)
    {
        var valores = new[] { chave + "|" + valor, outro }.Where(x => x != null).Select(x => x.Split('|')).ToList();
        return new Item
        {
            Nome = nome, Detalhe = ganho, Extra = obs, Status = valores.All(v => 0.Equals(Ler(v[0], v[1]))) ? "Desativado" : "Ativo",
            Direto = ativar => valores.ForEach(v => Gravar(v[0], v[1], ativar ? 1 : 0, RegistryValueKind.DWord))
        };
    }

    public static void InverterRecursos(List<Item> itens)
    {
        // Primeiro o que pede administrador: se for recusado, nada muda.
        ExecutarAdmin(itens.Where(i => i.Ligar != null).Select(i => i.Ativo ? i.Desligar : i.Ligar).ToList());
        foreach (var i in itens.Where(i => i.Direto != null)) i.Direto(!i.Ativo);
    }

    public static string Erros(IEnumerable<string> resultados)
    {
        return string.Join("\n", resultados.Where(r => r != null));
    }

    public static string Conferir(List<Item> antes, List<Item> depois)
    {
        return Erros(antes.Where(a => !a.Reiniciar && depois.Any(d => d.Nome == a.Nome && d.Status == a.Status)).Select(a => a.Nome + ": o Windows não aceitou a mudança.")
            .Concat(depois.Where(d => d.Status == "Sem efeito" && antes.Any(a => a.Nome == d.Nome)).Select(d => d.Nome + ": sem efeito até agora. Reinicie e confira.")));
    }

    // ---------- Energia e memória ----------

    // O Windows esconde o plano Desempenho Máximo; desbloquear é criar uma cópia dele. O GUID fixo da cópia evita criar outra a cada clique.
    const string ModeloMaximo = "e9a42b02-d5df-448d-aa00-03f14749eb61", CopiaMaximo = "0717a1ad-0000-4d45-9e5e-6d6178696d6f";

    // GUID do Desempenho Máximo em um texto do powercfg, ou null. Também procura pelo nome, para usar uma cópia que já exista.
    public static string PlanoMaximo(string texto)
    {
        var m = Regex.Match(texto, ModeloMaximo + "|" + CopiaMaximo + @"|[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}(?=[^\r\n]*\((Ultimate Performance|Desempenho M.{1,3}ximo)\))", RegexOptions.IgnoreCase);
        return m.Success ? m.Value : null;
    }

    public static bool DesempenhoMaximoAtivo()
    {
        string s;
        Executar("powercfg.exe", "/getactivescheme", out s);
        return PlanoMaximo(s) != null;
    }

    public static void AlternarEnergia() { if (DesempenhoMaximoAtivo()) DefinirEnergia(Equilibrado); else LigarDesempenhoMaximo(); }

    static void LigarDesempenhoMaximo()
    {
        string s;
        Executar("powercfg.exe", "/list", out s);
        string plano = PlanoMaximo(s);
        if (plano == null && Executar("powercfg.exe", "/duplicatescheme " + ModeloMaximo + " " + CopiaMaximo, out s) != 0)
            throw new Exception("O Windows não deixou desbloquear o plano Desempenho Máximo.");
        DefinirEnergia(plano ?? CopiaMaximo);
    }

    static void DefinirEnergia(string novo)
    {
        string s;
        Executar("powercfg.exe", "/list", out s);
        // Alguns notebooks escondem o plano de alto desempenho.
        if (!s.Contains(novo)) Executar("powercfg.exe", "/duplicatescheme " + novo + " " + novo, out s);
        if (Executar("powercfg.exe", "/setactive " + novo, out s) != 0)
            throw new Exception("O Windows recusou o plano de energia. Pode ser política da empresa.");
    }

    [StructLayout(LayoutKind.Sequential)]
    class MemoryStatusEx
    {
        public uint Tamanho = 64, Carga;
        public ulong Total, Livre, TotalPag, LivrePag, TotalVirt, LivreVirt, LivreExt;
    }
    [DllImport("kernel32.dll")]
    static extern bool GlobalMemoryStatusEx([In, Out] MemoryStatusEx m);

    public static string Memoria()
    {
        var m = new MemoryStatusEx();
        GlobalMemoryStatusEx(m);
        return string.Format("RAM em uso: {0:N1} de {1:N1} GB ({2}%)", (m.Total - m.Livre) / 1073741824.0, m.Total / 1073741824.0, m.Carga);
    }
}

static class Visual
{
    public static readonly Color Azul = Color.FromArgb(37, 99, 235), Escuro = Color.FromArgb(24, 32, 47), Realce = Color.FromArgb(45, 57, 78), Apagado = Color.FromArgb(160, 172, 192), Cinza = Color.FromArgb(90, 98, 112),
        Texto = Color.FromArgb(31, 41, 55), Borda = Color.FromArgb(214, 220, 229), Fundo = Color.FromArgb(247, 249, 252), Escolhido = Color.FromArgb(226, 236, 254), Verde = Color.FromArgb(21, 128, 61), Vermelho = Color.FromArgb(185, 28, 28);

    // Só a ação principal de cada tela é azul.
    public static Button Botao(Button b, bool principal = false)
    {
        b.FlatStyle = FlatStyle.Flat;
        b.Padding = new Padding(4, 2, 4, 2);
        Action pintar = () =>
        {
            var cor = b.Tag is Color ? (Color)b.Tag : Azul; // o de encerrar é vermelho
            b.BackColor = !b.Enabled ? Color.FromArgb(238, 240, 243) : principal ? cor : Color.White;
            b.ForeColor = principal ? Color.White : Texto;
            b.FlatAppearance.BorderColor = principal && b.Enabled ? cor : Color.FromArgb(200, 205, 213);
        };
        b.EnabledChanged += (s, e) => pintar();
        b.TextChanged += (s, e) => pintar(); // ligar e encerrar é o mesmo botão: a cor muda com o texto
        pintar();
        return b;
    }

    // Botão de escolha: um do grupo fica marcado.
    static RadioButton Opcao(RadioButton b, Color marcado, Color letra)
    {
        b.Appearance = Appearance.Button;
        b.FlatStyle = FlatStyle.Flat;
        b.BackColor = Color.White;
        b.FlatAppearance.CheckedBackColor = marcado;
        Action pintar = () => { b.ForeColor = b.Checked ? letra : Texto; b.FlatAppearance.BorderColor = b.Checked ? Azul : Borda; b.FlatAppearance.MouseOverBackColor = b.Checked ? marcado : Fundo; };
        b.CheckedChanged += (s, e) => pintar();
        pintar();
        return b;
    }
    public static RadioButton Modo(string texto) { return Opcao(new RadioButton { Text = texto, AutoSize = true, Margin = new Padding(0), Padding = new Padding(12, 2, 12, 2) }, Azul, Color.White); }

    // Cartão com o ícone em cima e o nome embaixo.
    public static RadioButton Cartao(string nome, Image icone, Size tamanho)
    {
        return Opcao(new RadioButton { Text = nome, Image = icone, Size = tamanho, AutoEllipsis = true, UseMnemonic = false, TextAlign = ContentAlignment.MiddleCenter, TextImageRelation = TextImageRelation.ImageAboveText, Margin = new Padding(0, 0, 8, 0) }, Escolhido, Texto);
    }

    public static Image Mais(int lado)
    {
        var b = new Bitmap(lado, lado);
        using (var g = Graphics.FromImage(b))
        using (var p = new Pen(Azul, lado / 12f)) { g.DrawLine(p, lado / 2, lado / 5, lado / 2, lado * 4 / 5); g.DrawLine(p, lado / 5, lado / 2, lado * 4 / 5, lado / 2); }
        return b;
    }

    // Símbolo de desligar: o círculo aberto em cima e o traço.
    public static void Desligar(Graphics g, float x, float y, float lado, Color cor)
    {
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using (var p = new Pen(cor, lado / 7) { StartCap = System.Drawing.Drawing2D.LineCap.Round, EndCap = System.Drawing.Drawing2D.LineCap.Round })
        {
            g.DrawArc(p, x, y + lado * 0.08f, lado, lado, 310, 280);
            g.DrawLine(p, x + lado / 2, y, x + lado / 2, y + lado * 0.5f);
        }
    }
    public static Image Desligar(int lado)
    {
        var b = new Bitmap(lado, lado);
        using (var g = Graphics.FromImage(b)) Desligar(g, lado * 0.12f, lado * 0.08f, lado * 0.74f, Color.White);
        return b;
    }

    public static void Contorno(Control c)
    {
        c.Paint += (s, e) => { using (var p = new Pen(Borda)) e.Graphics.DrawRectangle(p, 0, 0, c.Width - 1, c.Height - 1); };
        c.Resize += (s, e) => c.Invalidate();
    }
}

class Janela : Form
{
    readonly Label memoria = new Label { Dock = DockStyle.Bottom, ForeColor = Visual.Apagado, TextAlign = ContentAlignment.MiddleCenter };
    readonly CheckBox energia = new CheckBox { AutoSize = true, AutoCheck = false, Text = "Desempenho Máximo", Margin = new Padding(16, 7, 3, 3) };
    Image desligar;
    readonly Button turbo = new Button { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, TextImageRelation = TextImageRelation.ImageBeforeText, Margin = new Padding(0, 4, 12, 0) };
    readonly Label estado = new Label { AutoSize = true, Margin = new Padding(0, 14, 0, 0) };
    readonly RadioButton soTurbo = Visual.Modo("Modo turbo"), jogo = Visual.Modo("Modo jogo");
    const string Adicionar = "Adicionar app ou jogo...";
    readonly FlowLayoutPanel opcoes = new FlowLayoutPanel { AutoSize = true, Visible = false, Margin = new Padding(0, 8, 0, 0) };
    readonly FlowLayoutPanel jogos = new FlowLayoutPanel { AutoSize = true, Visible = false, Margin = new Padding(0, 12, 0, 0), AccessibleName = "Apps e jogos" }; // um cartão para cada, e o de adicionar no fim
    readonly ComboBox resolucao = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Resolução no jogo" };
    readonly CheckBox cheia = new CheckBox { AutoSize = true, Text = "Tela cheia", Margin = new Padding(12, 6, 12, 3) };
    readonly Button esquecer = new Button { AutoSize = true, Text = "Tirar da lista" };
    readonly ToolTip dica = new ToolTip();
    bool mostrandoTela;
    readonly CheckBox comBotao = new CheckBox { AutoSize = true, Text = "Botão de encerrar na tela", Margin = new Padding(16, 12, 0, 0) };
    public readonly BotaoDesligar Flutuante = new BotaoDesligar();
    readonly Button voltar = new Button { Dock = DockStyle.Fill, Text = TextoVoltar, Tag = Visual.Vermelho, TextImageRelation = TextImageRelation.ImageBeforeText, Margin = new Padding(0, 14, 0, 8) };
    readonly TableLayoutPanel telaJogo = new TableLayoutPanel { Dock = DockStyle.Fill, Visible = false, BackColor = Visual.Escuro, ColumnCount = 2, RowCount = 4 }; // no modo jogo, a janela encolhe e mostra só isto
    readonly Label situacao = new Label { AutoSize = true, Margin = new Padding(0, 0, 0, 8) };
    readonly PictureBox iconeJogo = new PictureBox { SizeMode = PictureBoxSizeMode.Zoom, Margin = new Padding(0, 0, 10, 0) };
    readonly Label nomeJogo = new Label { Dock = DockStyle.Fill, AutoEllipsis = true, UseMnemonic = false, ForeColor = Color.White, TextAlign = ContentAlignment.MiddleLeft, Margin = new Padding(0) };
    readonly Label recado = new Label { AutoSize = true, Margin = new Padding(0) };
    Stopwatch abrindo; // desde que a área de trabalho saiu; null depois que o app ou jogo aparece
    bool pequena, maximizada, nasceuPequena;
    Rectangle grande; // a janela antes de encolher
    const string TextoVoltar = "Encerrar Modo Turbo";
    const string AvisoReiniciar = "A área de trabalho não voltou.\n\nREINICIE O PC: Ctrl+Alt+Del, botão de energia, Reiniciar.";
    readonly Label observacao = new Label { AutoSize = true, ForeColor = Visual.Cinza, Margin = new Padding(0, 10, 0, 4) };
    const string SobreTurbo = "Fecha os programas que não estão marcados abaixo, para serviços dispensáveis e tira as animações. A área de trabalho continua normal.\n⚠ Salve seu trabalho antes.",
        SobreJogo = "Abre o app ou jogo com prioridade e para também a área de trabalho, o Windows Update, a pesquisa e a impressora.\n"
        + "⚠ Salve tudo antes: os outros programas, menos os marcados abaixo, são fechados à força.\n"
        + "Para sair: o botão de desligar na borda da tela, ou Alt+Tab até o Otimizador. Se a tela não voltar, reinicie o PC.";
    string avisoJogo = "";
    public readonly NotifyIcon Bandeja = new NotifyIcon { Text = "Otimizador", ContextMenuStrip = new ContextMenuStrip() };
    readonly Pagina paginaTurbo, paginaLimpeza;
    bool saindo, avisouBandeja;
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int RegisterWindowMessageW(string nome);
    [DllImport("user32.dll")]
    static extern bool ShowWindow(IntPtr janela, int modo);
    public static readonly int PedidoAbrir = RegisterWindowMessageW("OtimizadorAbrir"); // enviado por quem abre o programa pela segunda vez
    public readonly Monitoramento Monitor;
    public bool LerPontosAoAbrir = true; // os testes desligam, para não pedir administrador
    public readonly Func<Func<Task<string>>, Task> prepararTurbo; // bloqueia o botão enquanto a tarefa roda e mostra o resultado
    readonly FlowLayoutPanel controles = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, BackColor = Visual.Fundo, Padding = new Padding(14, 12, 14, 12) };
    readonly Panel lateral = new Panel { Dock = DockStyle.Left, BackColor = Visual.Escuro };
    readonly TabControl abas = new TabControl { Dock = DockStyle.Fill, Appearance = TabAppearance.FlatButtons, SizeMode = TabSizeMode.Fixed, ItemSize = new Size(0, 1), TabStop = false }; // sem as orelhas: quem troca é o menu lateral

    public Janela()
    {
        Text = "Otimizador - " + Sistema.EsteWindows;
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (ArgumentException) { } // aberto de uma pasta de rede: fica o ícone padrão
        Font = new Font("Segoe UI", 10);
        BackColor = Color.White;
        var area = Screen.PrimaryScreen.WorkingArea; // em tela pequena ou com zoom alto, a janela não pode passar da borda
        ClientSize = new Size(Math.Min(DeviceDpi * 14, area.Width - DeviceDpi / 4), Math.Min(DeviceDpi * 27 / 4, area.Height - DeviceDpi / 2));
        StartPosition = FormStartPosition.CenterScreen;

        lateral.Width = DeviceDpi * 2;
        var modos = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0) };
        modos.Controls.AddRange(new Control[] { soTurbo, jogo });
        MontarOpcoes();
        controles.Controls.AddRange(new Control[] { modos, energia, jogos, opcoes, observacao, Visual.Botao(turbo, true), estado, comBotao });
        foreach (Control c in new Control[] { energia, jogos, opcoes, observacao }) controles.SetFlowBreak(c, true);
        Visual.Contorno(controles);
        controles.Resize += (s, e) =>
        {
            if (observacao.MaximumSize.Width == LarguraLivre) return;
            observacao.MaximumSize = new Size(LarguraLivre, 0);
            AjustarCartoes();
            // A altura já foi decidida com a largura antiga: arruma de novo quando esta volta terminar, senão o botão pode ficar cortado.
            if (IsHandleCreated) BeginInvoke(new Action(() => { if (!IsDisposed) controles.Parent.PerformLayout(controles, "Bounds"); }));
        };
        jogo.CheckedChanged += (s, e) =>
        {
            controles.SuspendLayout();
            jogos.Visible = opcoes.Visible = jogo.Checked;
            controles.Controls.SetChildIndex(jogos, 2); // ao aparecer pela primeira vez, o Windows Forms troca os dois de lugar
            MostrarEnergia();
            controles.ResumeLayout();
        };
        soTurbo.Checked = true;
        MontarTelaJogo();
        dica.SetToolTip(comBotao, "Com o turbo ligado, um botão translúcido fica escondido na borda da tela, por cima do app ou jogo.\nPasse o mouse nele para aparecer; arraste para mudar de lugar.");
        comBotao.Checked = Flutuante.Ligado;
        comBotao.CheckedChanged += (s, e) => { Flutuante.Ligado = comBotao.Checked; Flutuante.Salvar(); MostrarBotao(); };
        turbo.EnabledChanged += (s, e) => MostrarBotao(); // some enquanto liga ou desliga
        Flutuante.AoClicar = () => Encerrar(true);
        voltar.Click += async (s, e) => { if (!Sistema.ModoJogo || ConfirmarFim(this)) await EncerrarJogo(); };
        FormClosing += (s, e) =>
        {
            // Desligar ou reiniciar o PC nunca é impedido.
            if (e.CloseReason == CloseReason.WindowsShutDown) { Sistema.EncerrarModoJogo(); return; }
            // O X só esconde: o programa continua perto do relógio. Sem a barra de tarefas não haveria ícone para voltar.
            if (e.CloseReason == CloseReason.UserClosing && !saindo && !Sistema.ModoJogo && Sistema.AreaDeTrabalhoAberta)
            {
                e.Cancel = true;
                Hide();
                Sistema.Enxugar();
                if (!avisouBandeja) Bandeja.ShowBalloonTip(5000, "Otimizador", "Continua aberto aqui, perto do relógio. Para fechar, clique com o botão direito e escolha \"Sair\".", ToolTipIcon.Info);
                avisouBandeja = true;
                return;
            }
            string ocupado = Ocupado(); // fechar no meio deixaria tudo pela metade
            if (!Sistema.ModoJogo && ocupado == null) return;
            e.Cancel = true;
            if (e.CloseReason == CloseReason.UserClosing) Avisar(ocupado ?? "Clique em \"Encerrar Modo Turbo\" antes de fechar.");
        };
        FormClosed += (s, e) =>
        {
            // Nunca deixa o PC sem área de trabalho e sem o botão que a traz de volta.
            if (e.CloseReason != CloseReason.WindowsShutDown) { Sistema.AbrirAreaDeTrabalho(); return; }
            try { Sistema.DevolverAoDesligar(); } catch (Exception) { } // um aviso aqui prenderia o desligamento
        };

        var geral = Aba("Visão geral", "As peças do seu PC e o que dá para melhorar.", new[] { "Item", "Neste PC", "Situação", "Dica" }, null, Sistema.VisaoGeral, null, null);
        geral.Lista.CheckBoxes = false;
        geral.Lista.MultiSelect = false;
        var larguras = new[] { 1.9, 4.2, 1.2, 4.2 };
        for (int i = 0; i < larguras.Length; i++) geral.Lista.Columns[i].Width = (int)(DeviceDpi * larguras[i]);
        Quadro(geral, "Dica", Sistema.Recomendacoes, i => i.Nome + ": " + i.Status + "\r\n" + (i.Extra == "" ? "Nada a fazer." : i.Extra));

        var modo = Aba("Jogo e turbo", "Deixe o PC livre para o jogo e veja o ganho medido.", new[] { "Continua aberto", "Memória", "CPU", "Situação" }, null, Sistema.ListaTurbo, null, null);
        modo.Intervalo = 5;
        paginaTurbo = modo;
        larguras = new[] { 2.4, 0.95, 0.75 };
        for (int i = 0; i < larguras.Length; i++) modo.Lista.Columns[i].Width = (int)(DeviceDpi * larguras[i]);
        QuadroResultado(modo);
        Lembrar(modo, "excecoes.txt");
        // Em tela baixa, a lista precisa do espaço da explicação; o aviso de salvar também aparece ao clicar.
        modo.Lista.Parent.Resize += (s, e) => observacao.Visible = modo.Lista.Parent.Height > DeviceDpi * 6;
        // Entre o título e a lista, com um espaço antes dela.
        int lugar = modo.Lista.Parent.Controls.IndexOf(modo.Rodape) + 1;
        modo.Lista.Parent.Controls.Add(controles);
        modo.Lista.Parent.Controls.SetChildIndex(controles, lugar);
        var espaco = new Panel { Dock = DockStyle.Top, Height = DeviceDpi / 8 };
        modo.Lista.Parent.Controls.Add(espaco);
        modo.Lista.Parent.Controls.SetChildIndex(espaco, lugar);

        var abertos = Aba("Aplicativos abertos", "Marque o que quer fechar. Sua escolha fica salva.", new[] { "Nome", "Memória", "CPU", "Situação" }, "Fechar marcados", Sistema.Abertos,
            "Salve seu trabalho. Fechar?", itens => Sistema.Erros(Sistema.FecharTodos(itens)));
        abertos.Intervalo = 5;
        Lembrar(abertos, "fechar.txt"); // "Marcar todos" não é salvo
        abertos.Botao("Marcar todos", () =>
        {
            var linhas = abertos.Lista.Items.Cast<ListViewItem>().Where(l => !Sistema.Essencial(l.Text)).ToList();
            bool marcar = linhas.Any(l => !l.Checked);
            abertos.Enchendo = true;
            foreach (var l in linhas) l.Checked = marcar;
            abertos.Enchendo = false;
            if (!marcar) Sistema.SalvarLinhas("fechar.txt", new string[0]);
        });
        var partidas = Aba("O que abre sozinho", "O que liga junto com o PC e não é do Windows. Menos itens, PC mais leve. Clique em uma linha para ver o que ela faz.", new[] { "Nome", "Status", "Situação", "Uso agora", "Quando abre", "Feito por" }, "Ativar/desativar marcados", Sistema.PartidasComUso,
            "Ativar ou desativar estes itens? Dá para voltar atrás nesta tela.", Sistema.InverterPartidas);
        partidas.Botao("Remover de vez...", async () =>
        {
            var itens = partidas.Marcados;
            if (itens.Count == 0) { Avisar("Marque pelo menos um item."); return; }
            if (MessageBox.Show(this, "Remover de vez? Eles não abrem mais sozinhos.\nO programa continua instalado. Uma cópia do agendamento fica guardada.\n\n" + Resumir(itens.Select(i => "• " + i.Nome + ": " + i.Extra).ToList()),
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes) await partidas.Rodar(() => Sistema.RemoverPartidas(itens));
        });
        partidas.Intervalo = 5;
        larguras = new[] { 2.6, 0.95, 1.05, 2, 2.2, 2.4 };
        for (int i = 0; i < larguras.Length; i++) partidas.Lista.Columns[i].Width = (int)(DeviceDpi * larguras[i]);
        Quadro(partidas, "Detalhes do item", Sistema.ResumoPartidas, i => i.Exame);
        var apps = Aba("Desinstalar apps", "Remova programas e apps da Loja que você não usa.", new[] { "Nome", "Sugestão", "Detalhes" }, "Desinstalar marcados", Sistema.Apps,
            "Apps da Loja: são removidos na hora, com os dados.\nProgramas: abre o desinstalador de cada um, um por vez.\n\nDesinstalar?", itens => Sistema.Erros(itens.Select(Sistema.Desinstalar)));
        apps.Andamento = "Desinstalando, aguarde...\nSe abrir uma janela, termine nela.";
        apps.Botao("Abrir a lista do Windows...", () => Process.Start("ms-settings:appsfeatures"));
        Aba("Ajustes do Windows", "Só o que deixa de rodar, baixar ou desenhar algo. Dá para voltar atrás quando quiser.", new[] { "Nome", "Status", "Ganho", "O que muda" }, "Ativar/desativar marcados", Sistema.Recursos,
            "Alguns itens só valem depois de reiniciar o PC. Continuar?", itens => { Sistema.InverterRecursos(itens); return Sistema.Conferir(itens, Sistema.Recursos()); }).Intervalo = 5;
        var politicas = Aba("Políticas", "Ajustes avançados. Clique em uma linha para ver os detalhes.", new[] { "Nome", "Status", "Neste Windows", "Ganho", "Risco" }, "Ativar/desativar marcados", Sistema.PoliticasET,
            "Itens com ⚠ podem não funcionar aqui. Reinicie o PC depois. Continuar?", itens => { Sistema.InverterRecursos(itens); return Sistema.Conferir(itens, Sistema.PoliticasET()); });
        politicas.Intervalo = 10;
        larguras = new[] { 2.9, 0.95, 2.3, 2.7, 3.4 };
        for (int i = 0; i < larguras.Length; i++) politicas.Lista.Columns[i].Width = (int)(DeviceDpi * larguras[i]);
        Quadro(politicas, "Detalhes da política", Sistema.ResumoPoliticas, i => i.Exame);
        var limpeza = Aba("Limpeza", "Apague arquivos que só ocupam espaço.", new[] { "Nome", "Tamanho", "Observação" }, "Limpar marcados", Sistema.Limpeza,
            "Os arquivos são apagados de vez, sem Lixeira. Limpar?", Sistema.Limpar);
        paginaLimpeza = limpeza;
        limpeza.Intervalo = 60; // percorre pastas inteiras: é a leitura mais cara
        limpeza.Andamento = "Limpando, aguarde...\nVocê pode usar as outras telas.";
        Aba("⚠ Zona de risco", "Pode afetar a segurança do PC. Leia o risco antes de aplicar.", new[] { "Nome", "Status", "Ganho", "Risco" }, "Aplicar marcados", Sistema.Risco,
            "ZONA DE RISCO. Em PC da empresa, só com autorização da TI. Continuar?", itens =>
            {
                bool criar = false;
                if (itens.Any(Sistema.PrecisaPonto))
                {
                    var r = (DialogResult)Invoke(new Func<DialogResult>(() => MessageBox.Show(this, "Criar um ponto de restauração antes? (recomendado)\n\nLiga a Proteção do Sistema, se preciso. Leva alguns minutos.", Text, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question)));
                    if (r == DialogResult.Cancel) return "";
                    criar = r == DialogResult.Yes;
                }
                if (criar) Sistema.CriarPonto(); // se falhar, nada é aplicado
                return Sistema.ExecutarRisco(itens);
            });
        var sensores = Aba("Monitoramento", "Marque o que deve aparecer no jogo. Clique em uma linha para ver o gráfico.", new[] { "Aparece no jogo", "Agora", "Mínimo", "Máximo", "Observação" }, null,
            () => Sistema.Sensores().Where(x => !Sistema.Faltam().Contains(x.Id)).Select(x => new Item { Nome = x.Nome, Status = "—", Aviso = "—", Detalhe = "—", Extra = x.Nota }).ToList(), null, null);
        larguras = new[] { 3.6, 1.2, 1.2, 1.2, 3 };
        for (int i = 0; i < larguras.Length; i++) sensores.Lista.Columns[i].Width = (int)(DeviceDpi * larguras[i]);
        sensores.Intervalo = -1; // os valores têm o próprio relógio
        Monitor = new Monitoramento(this, sensores);
        Flutuante.Owner = Monitor.Painel.Dona; // dona invisível: continua na tela com a janela minimizada ou escondida
        var pontos = Aba("Restauração", "Volte o Windows para um dia em que ele estava bem.", new[] { "Nome", "Número", "Data" }, "Voltar para o ponto marcado", Sistema.Pontos,
            "O PC vai REINICIAR agora. Salve tudo.\nProgramas e drivers voltam a essa data; seus documentos não mudam. Continuar?", Sistema.VoltarPonto);
        pontos.Botao("Criar ponto agora", async () =>
        {
            if (MessageBox.Show(this, "Criar um ponto de restauração agora?\n\nLiga a Proteção do Sistema, se preciso. Leva alguns minutos.", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                await pontos.Rodar(Sistema.CriarPonto);
        });
        pontos.Botao("Buscar pontos", async () => await pontos.Rodar(Sistema.BuscarPontos));
        pontos.Botao("Excluir marcados", async () =>
        {
            var reais = pontos.Todos.Where(i => i.Status != "").ToList();
            var marcados = pontos.Marcados.Where(i => i.Status != "").ToList();
            if (marcados.Count == 0) { Avisar("Marque pelo menos um ponto de restauração."); return; }
            if (MessageBox.Show(this, "Excluir de vez? NÃO dá para desfazer.\n\n" + Resumir(marcados.Select(i => "• " + i.Nome + ", de " + i.Detalhe).ToList())
                + (marcados.Count == reais.Count ? "\n\n⚠ São TODOS os pontos da lista: você ficará sem nenhum para voltar o Windows." : ""),
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes)
                await pontos.Rodar(() => Sistema.ExcluirPontos(marcados));
        });
        // O Windows só mostra os pontos ao administrador: pede a permissão uma vez, na primeira vez que a tela abre.
        bool leuPontos = false;
        pontos.Lista.Parent.VisibleChanged += async (s, e) =>
        {
            if (leuPontos || !LerPontosAoAbrir || !pontos.Lista.Parent.Visible || Sistema.Economizando) return;
            leuPontos = true;
            while (!pontos.Lista.Enabled && !IsDisposed) await Task.Delay(50); // a leitura da lista salva vem antes
            if (!IsDisposed) await pontos.Rodar(Sistema.BuscarPontosAoAbrir);
        };

        Controls.Add(abas);
        MontarMenu();
        Controls.Add(lateral); // por último, para ocupar a altura toda

        energia.Click += async (s, e) =>
        {
            energia.Enabled = false;
            try { await Task.Run((Action)Sistema.AlternarEnergia); } catch (Exception x) { Avisar(x.Message); }
            MostrarEnergia();
            energia.Enabled = true;
        };
        prepararTurbo = async tarefa =>
        {
            turbo.Enabled = false;
            turbo.Text = "Medindo e preparando, aguarde...";
            string mensagem = null;
            try { mensagem = await tarefa(); }
            catch (Exception x) { mensagem = x.Message; }
            MostrarModoJogo();
            MostrarEnergia();
            turbo.Enabled = true;
            MostrarMemoria();
            if (mensagem != null) { if (mensagem != "") Avisar(mensagem); await modo.Rodar(null); }
            if (Sistema.Economizando) await Task.Run((Action)Sistema.Enxugar);
        };
        turbo.Click += async (s, e) =>
        {
            if (!jogo.Checked) { await prepararTurbo(AlternarTurbo); return; }
            string arquivo = JogoEscolhido ?? AdicionarJogo();
            if (arquivo != null) await prepararTurbo(() => Jogar(arquivo));
        };
        // Modo jogo de antes de reiniciar o PC: a área de trabalho já voltou.
        if (Sistema.ModoJogo && Sistema.AreaDeTrabalhoAberta) Sistema.EncerrarModoJogo();
        else if (Sistema.ModoJogo) Sistema.RetomarResolucao();
        MostrarModoJogo();
        MostrarEnergia();
        MostrarMemoria();
        Load += (s, e) => { if (Sistema.TurboLigado) abas.SelectedTab = (TabPage)modo.Lista.Parent; }; // o botão de encerrar está lá; antes de a janela existir, o menu não acompanharia
        MontarBandeja();
        Resize += (s, e) => { if (WindowState == FormWindowState.Minimized) Sistema.Enxugar(); };
        // Telas caras de ler (abrem o PowerShell) só se atualizam quando você volta para o programa.
        // Sem tela selecionada: a janela ganha o foco antes de as telas existirem.
        Func<Pagina> atual = () => abas.SelectedTab == null || !abas.Visible || Sistema.Economizando ? null : (Pagina)abas.SelectedTab.Tag;
        Activated += (s, e) => { var p = atual(); if (p != null && p.Intervalo == 0 && p.Idade > 15) { var t = p.Renovar(); } };
        var relogio = new System.Windows.Forms.Timer { Interval = 2000, Enabled = true };
        relogio.Tick += (s, e) =>
        {
            MostrarModoJogo();
            MostrarBotao();
            relogio.Interval = Sistema.ModoJogo && !Sistema.TelaPendente && abrindo == null ? 5000 : 2000;
            if (WindowState != FormWindowState.Minimized) MostrarMemoria();
            var p = atual();
            if (p != null && turbo.Enabled && WindowState != FormWindowState.Minimized && p.Intervalo > 0 && p.Idade >= p.Intervalo) { var t = p.Renovar(); }
            Sistema.VigiarReabertos();
            Sistema.NotarTelaCheia();
            Sistema.AnotarPartida();
            if (!Sistema.ModoJogo) { if (Sistema.TurboLigado) Sistema.PriorizarJogo(true); return; }
            // Falha aqui (ex.: antivírus) não pode abrir um aviso sobre o jogo a cada volta.
            try { if (!Sistema.VigiaAtivo) Sistema.LancarVigia(); } catch (Exception) { }
            Sistema.PriorizarJogo();
            Sistema.EncherTela();
        };
        // Os segundos de "Ligado há" andam sem reler o resto da tela.
        var segundos = new System.Windows.Forms.Timer { Interval = 1000, Enabled = true };
        segundos.Tick += (s, e) =>
        {
            if (!geral.Lista.Visible || WindowState == FormWindowState.Minimized || Sistema.Economizando) return;
            foreach (ListViewItem l in geral.Lista.Items) if (l.Text == "Ligado há") l.SubItems[1].Text = Sistema.Duracao(Sistema.LigadoHa);
        };
        FormClosed += (s, e) => { relogio.Dispose(); segundos.Dispose(); Flutuante.Dispose(); Sistema.FecharPartida(); };
        // O PC foi desligado com o turbo ligado: ele já acabou, mas com a Inicialização Rápida os serviços não voltam sozinhos, e religar pede administrador.
        Shown += async (s, e) =>
        {
            if (!Sistema.SobrouTurbo || Sistema.ModoJogo) return;
            var parados = Sistema.ParadosPeloTurbo();
            bool religar = parados.Count > 0 && MessageBox.Show(this, "Estes serviços continuam parados desde a última vez que você usou o modo turbo, porque a Inicialização Rápida do Windows não os religa quando o PC liga:\n\n" + string.Join(", ", parados)
                + "\n\nReligar agora? Pede administrador.\nSe escolher Não, eles voltam quando você usar \"Reiniciar\" no Windows.", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;
            await prepararTurbo(() => Task.Run(() => Sistema.ArrumarSobra(religar)));
        };
    }

    // ---------- Ícone perto do relógio ----------

    void MontarBandeja()
    {
        Bandeja.Icon = new Icon(Icon, SystemInformation.SmallIconSize);
        Bandeja.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) Abrir(); };
        Bandeja.ContextMenuStrip.Opening += (s, e) => { MontarMenuBandeja(); e.Cancel = false; }; // vazio, o Windows Forms cancelaria
        Load += (s, e) => Bandeja.Visible = true;
        FormClosed += (s, e) => Bandeja.Dispose(); // senão o ícone fica lá até passar o mouse
    }

    public void MontarMenuBandeja()
    {
        var menu = Bandeja.ContextMenuStrip.Items;
        foreach (var velho in menu.Cast<ToolStripItem>().ToList()) velho.Dispose(); // também tira do menu
        menu.Add("Abrir o Otimizador", null, (s, e) => Abrir());
        menu.Add(new ToolStripSeparator());
        if (Sistema.ModoJogo) { menu.Add(TextoVoltar, null, (s, e) => Encerrar(false)); return; }
        if (Sistema.TurboLigado) menu.Add(TextoVoltar, null, (s, e) => Encerrar(false));
        else menu.Add("Ligar modo turbo", null, async (s, e) => { if (Preparar(paginaTurbo)) await prepararTurbo(AlternarTurbo); });

        var lista = new ToolStripMenuItem("Modo jogo");
        Action<string, string, string> jogo = (texto, arquivo, aberto) => lista.DropDownItems.Add(texto.Replace("&", "&&"), arquivo == null ? null : Sistema.Icone(arquivo), async (s, e) =>
        {
            if (!Preparar(paginaTurbo)) return;
            string escolhido = arquivo ?? AdicionarJogo();
            if (escolhido != null) await prepararTurbo(() => Jogar(escolhido, aberto));
        });
        Action<string> titulo = t => lista.DropDownItems.Add(new ToolStripMenuItem(t) { Enabled = false });
        var abertos = Sistema.ProgramasAbertos();
        if (abertos.Count > 0) titulo("Já aberto:");
        foreach (var i in abertos) jogo(i.Detalhe.Length > 45 ? i.Detalhe.Substring(0, 45) + "..." : i.Detalhe, i.Exe, i.Nome);
        var salvos = Sistema.Jogos().Where(File.Exists).ToList();
        if (salvos.Count > 0) titulo("Abrir da sua lista:");
        foreach (var arquivo in salvos) jogo(Path.GetFileNameWithoutExtension(arquivo), arquivo, null);
        lista.DropDownItems.Add(new ToolStripSeparator());
        jogo(Adicionar, null, null);
        menu.Add(lista);

        menu.Add("Limpar caches e temporários", null, async (s, e) =>
        {
            if (!Preparar(paginaLimpeza)) return;
            while (!paginaLimpeza.Lista.Enabled && !IsDisposed) await Task.Delay(50); // a lista ainda está sendo lida
            if (CanFocus && Ocupado() == null) paginaLimpeza.Executar(paginaLimpeza.Todos.Where(i => Sistema.CacheOuTemporario(i.Nome)).ToList());
        });
        menu.Add(new ToolStripSeparator());
        menu.Add("Sair", null, (s, e) => { saindo = true; Close(); saindo = false; });
    }

    public void Abrir()
    {
        Show();
        if (WindowState == FormWindowState.Minimized) ShowWindow(Handle, 9); // 9 = como estava antes de minimizar, também se era maximizada
        Activate();
    }

    // Pelo ícone perto do relógio ou pelo botão na borda da tela.
    async void Encerrar(bool pelaBorda)
    {
        var frente = Sistema.GetForegroundWindow();
        if (pelaBorda && Sistema.MostrarPergunta(Handle)) return;
        if (!pelaBorda) { Abrir(); if (!CanFocus) return; } // uma pergunta aberta bloqueia a janela
        // Pela borda, a pergunta aparece por cima do jogo, sem trazer o Otimizador; se a resposta for não, o jogo volta para a frente.
        if (!ConfirmarFim(pelaBorda ? (Form)Flutuante : this)) { if (pelaBorda) Sistema.SwitchToThisWindow(frente, true); return; }
        if (Sistema.ModoJogo) { Abrir(); await EncerrarJogo(); }
        else if (Sistema.TurboLigado && Preparar(paginaTurbo)) await prepararTurbo(() => Task.Run((Func<string>)Sistema.DesligarTurbo));
    }

    bool perguntando;
    bool ConfirmarFim(Form dona)
    {
        if (perguntando) return false; // clique duplo, ou pela borda e pela janela ao mesmo tempo
        perguntando = true;
        try { return MessageBox.Show(dona, "Encerrar o modo turbo?\n\nO que está aberto continua aberto, e o Windows volta ao normal.", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes; }
        finally { perguntando = false; }
    }

    async Task EncerrarJogo()
    {
        voltar.Enabled = false;
        voltar.Text = "Encerrando, aguarde...";
        turbo.Enabled = false; // a janela normal pode aparecer antes de o turbo terminar de desligar
        string aviso = await SairDoJogo();
        turbo.Enabled = voltar.Enabled = true;
        voltar.Text = TextoVoltar;
        MostrarModoJogo();
        MostrarEnergia();
        Avisar(aviso);
    }

    void MostrarBotao() { Flutuante.Mostrar(comBotao.Checked && turbo.Enabled && Sistema.Economizando); }

    // Mostra a janela na tela pedida, para as perguntas e o andamento aparecerem. false se já há uma pergunta ou algo em andamento.
    bool Preparar(Pagina p)
    {
        Abrir();
        if (!CanFocus) return false; // uma pergunta aberta bloqueia a janela
        string ocupado = Ocupado();
        if (ocupado != null) { Avisar(ocupado); return false; }
        abas.SelectedTab = (TabPage)p.Lista.Parent;
        return true;
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == PedidoAbrir) Abrir();
        base.WndProc(ref m);
    }

    // Menu lateral: cada botão abre uma aba, separadas por assunto.
    void MontarMenu()
    {
        var menu = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true };
        var grupos = new Dictionary<int, string> { { 0, "INÍCIO" }, { 2, "PROGRAMAS" }, { 5, "WINDOWS" }, { 9, "ACOMPANHAR" } };
        var botoes = new List<RadioButton>();
        for (int i = 0; i < abas.TabCount; i++)
        {
            int n = i;
            if (grupos.ContainsKey(i)) menu.Controls.Add(new Label { Text = grupos[i], AutoSize = true, ForeColor = Visual.Apagado, Font = new Font(Font.FontFamily, 8, FontStyle.Bold), Margin = new Padding(DeviceDpi / 8, DeviceDpi / 9, 0, 2) });
            var b = new RadioButton { Text = abas.TabPages[i].Text, Appearance = Appearance.Button, FlatStyle = FlatStyle.Flat, ForeColor = Color.White, TextAlign = ContentAlignment.MiddleLeft,
                Size = new Size(lateral.Width, DeviceDpi / 3), Margin = new Padding(0), Padding = new Padding(DeviceDpi / 10, 0, 0, 0), Checked = i == 0 };
            b.FlatAppearance.BorderSize = 0;
            b.FlatAppearance.CheckedBackColor = Visual.Azul;
            b.FlatAppearance.MouseOverBackColor = Visual.Realce;
            b.CheckedChanged += (s, e) => { if (b.Checked) abas.SelectedIndex = n; };
            botoes.Add(b);
            menu.Controls.Add(b);
        }
        // Em janela baixa, a barra de rolagem ocupa parte da largura.
        Action larguraMenu = () => { bool rola = menu.Controls.Cast<Control>().Sum(c => c.Height + c.Margin.Vertical) > menu.Height; foreach (var b in botoes) b.Width = lateral.Width - (rola ? SystemInformation.VerticalScrollBarWidth : 0); menu.PerformLayout(); };
        menu.SizeChanged += (s, e) => larguraMenu();
        abas.SelectedIndexChanged += (s, e) => botoes[abas.SelectedIndex].Checked = true; // Ctrl+Tab também troca
        memoria.Height = DeviceDpi * 3 / 8;
        memoria.Font = new Font(Font.FontFamily, 8);
        lateral.Controls.Add(menu);
        lateral.Controls.Add(memoria);
        lateral.Controls.Add(new Label { Dock = DockStyle.Bottom, Height = DeviceDpi / 3, Text = "Desenvolvido por IBDS", ForeColor = Visual.Apagado, Font = new Font(Font.FontFamily, 8), TextAlign = ContentAlignment.MiddleCenter });
        lateral.Controls.Add(new Label { Dock = DockStyle.Top, Height = DeviceDpi / 4, Text = Sistema.EsteWindows, ForeColor = Visual.Apagado, Font = new Font(Font.FontFamily, 8), Padding = new Padding(DeviceDpi / 10, 0, 0, 0) });
        lateral.Controls.Add(new Label { Dock = DockStyle.Top, Height = DeviceDpi / 2, Text = "Otimizador", ForeColor = Color.White, Font = new Font(Font.FontFamily, 15, FontStyle.Bold), TextAlign = ContentAlignment.BottomLeft, Padding = new Padding(DeviceDpi / 12, 0, 0, 0) });
    }

    // O que ainda está em andamento, ou null. Só ler uma lista não impede de fechar.
    public string Ocupado()
    {
        if (!turbo.Enabled) return "Aguarde o modo turbo terminar.";
        var aba = abas.TabPages.Cast<TabPage>().FirstOrDefault(t => ((Pagina)t.Tag).Ocupada);
        return aba == null ? null : "Aguarde a tela \"" + aba.Text + "\" terminar.";
    }

    public void MostrarModoJogo()
    {
        bool ligado = Sistema.ModoJogo;
        if (ligado) jogo.Checked = true;
        jogo.Enabled = !ligado;
        // Sem barra de tarefas, minimizada a janela seria difícil de achar. Só grava se mudou: gravar MinimizeBox redesenha a janela inteira, e a cada volta do relógio ela piscava.
        if (MinimizeBox == ligado) MinimizeBox = !ligado;
        // Também aparece se o Windows Explorer estiver parado por outro motivo.
        // Numa variável, porque ler Visible antes de a janela aparecer sempre devolve false.
        bool soBotao = ligado || !Sistema.AreaDeTrabalhoAberta;
        if (soBotao) lateral.Visible = abas.Visible = false;
        if (soBotao != pequena && WindowState != FormWindowState.Minimized) Encolher(soBotao); // minimizada, espera voltar: mexer agora tiraria o jogo da frente
        else if (abrindo != null) MostrarSituacao();
        telaJogo.Visible = soBotao;
        if (!soBotao) lateral.Visible = abas.Visible = true;
    }

    void MontarTelaJogo()
    {
        telaJogo.Padding = new Padding(DeviceDpi / 5, DeviceDpi / 6, DeviceDpi / 5, DeviceDpi / 8);
        telaJogo.ColumnStyles.Add(new ColumnStyle());
        telaJogo.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 4; i++) telaJogo.RowStyles.Add(i == 2 ? new RowStyle(SizeType.Percent, 100) : new RowStyle());
        situacao.Font = new Font(Font.FontFamily, 9, FontStyle.Bold);
        iconeJogo.Size = new Size(DeviceDpi * 3 / 8, DeviceDpi * 3 / 8);
        nomeJogo.Font = new Font(Font.FontFamily, 13, FontStyle.Bold);
        voltar.Font = new Font(Font.FontFamily, 12, FontStyle.Bold);
        voltar.Image = desligar = Visual.Desligar(DeviceDpi * 2 / 9);
        Visual.Botao(voltar, true);
        telaJogo.Controls.Add(situacao, 0, 0);
        telaJogo.Controls.Add(iconeJogo, 0, 1);
        telaJogo.Controls.Add(nomeJogo, 1, 1);
        telaJogo.Controls.Add(voltar, 0, 2);
        recado.Font = new Font(Font.FontFamily, 8);
        telaJogo.Controls.Add(recado, 0, 3);
        foreach (Control c in telaJogo.Controls) if (c != iconeJogo && c != nomeJogo) telaJogo.SetColumnSpan(c, 2);
        Controls.Add(telaJogo);
    }

    void MostrarSituacao()
    {
        // Um minuto é o limite: há jogo que não se deixa reconhecer.
        if (abrindo != null && (abrindo.Elapsed.TotalSeconds > 60 || Sistema.JogoApareceu())) abrindo = null;
        situacao.Text = abrindo != null ? "● Abrindo, aguarde..." : Sistema.ModoJogo ? "● Modo turbo ligado" : "● A área de trabalho parou";
        situacao.ForeColor = abrindo != null ? Color.FromArgb(251, 191, 36) : Color.FromArgb(74, 222, 128);
        recado.Text = abrindo != null ? "O app ou jogo está abrindo. Aguarde alguns instantes." : "Alt+Tab volta para o app ou jogo.";
        recado.ForeColor = abrindo != null ? Color.White : Visual.Apagado;
    }

    void Encolher(bool sim)
    {
        pequena = sim;
        MaximizeBox = !sim;
        if (!sim)
        {
            Bounds = grande;
            if (nasceuPequena) CenterToScreen();
            if (maximizada) WindowState = FormWindowState.Maximized;
            return;
        }
        bool jogando = Sistema.ModoJogo; // o Windows Explorer também pode ter parado por outro motivo
        abrindo = jogando ? Stopwatch.StartNew() : null;
        MostrarSituacao();
        nomeJogo.Text = jogando ? Path.GetFileNameWithoutExtension(Sistema.JogoAberto) : "Otimizador";
        if (iconeJogo.Image != null) iconeJogo.Image.Dispose();
        iconeJogo.Image = jogando ? Sistema.Icone(Sistema.JogoAberto) : Icon.ToBitmap();
        maximizada = WindowState == FormWindowState.Maximized;
        if (maximizada) WindowState = FormWindowState.Normal;
        nasceuPequena = !IsHandleCreated; // reaberta pelo vigia: ainda não tem lugar na tela
        grande = Bounds;
        ClientSize = new Size(DeviceDpi * 15 / 4, DeviceDpi * 2);
        if (!nasceuPequena) CenterToScreen();
    }

    // ---------- Escolha do jogo e da tela dele ----------

    string JogoEscolhido { get { return jogos.Controls.OfType<RadioButton>().Where(c => c.Checked).Select(c => (string)c.Tag).FirstOrDefault(); } }

    void MontarOpcoes()
    {
        Func<string, Label> rotulo = t => new Label { Text = t, AutoSize = true, Margin = new Padding(0, 8, 0, 3) };
        resolucao.Width = DeviceDpi * 7 / 4;
        dica.SetToolTip(cheia, "Se o app ou jogo permitir");
        resolucao.Items.Add("Não mudar");
        resolucao.Items.AddRange(Sistema.Resolucoes().ToArray());
        opcoes.Controls.AddRange(new Control[] { rotulo("Resolução:"), resolucao, cheia, Visual.Botao(esquecer) });
        var mais = Visual.Botao(new Button { Text = Adicionar, Image = Visual.Mais(DeviceDpi / 3), Size = Cartao, TextImageRelation = TextImageRelation.ImageAboveText, Margin = new Padding(0), Font = new Font(Font.FontFamily, 9) });
        mais.Click += (s, e) => AdicionarJogo();
        jogos.Controls.Add(mais);
        // Escolher uma resolução já marca a tela cheia, que é o que se espera; dá para desmarcar.
        resolucao.SelectedIndexChanged += (s, e) => { if (mostrandoTela) return; if (resolucao.SelectedIndex > 0 && !cheia.Checked) cheia.Checked = true; else GuardarTela(); };
        cheia.CheckedChanged += (s, e) => { if (!mostrandoTela) GuardarTela(); };
        esquecer.Click += (s, e) => { Sistema.EsquecerJogo(JogoEscolhido); MostrarJogos(); };
        MostrarJogos();
    }

    void GuardarTela() { Sistema.GuardarTela(JogoEscolhido, resolucao.SelectedIndex > 0 ? resolucao.Text : "", cheia.Checked); }

    int LarguraLivre { get { return Math.Max(DeviceDpi, controles.Width - controles.Padding.Horizontal); } }
    // Cinco apps e o de adicionar cabem numa linha só, também em janela pequena.
    Size Cartao { get { return new Size(Math.Min(DeviceDpi * 27 / 25, LarguraLivre / 6 - 8), DeviceDpi); } }
    void AjustarCartoes() { foreach (Control c in jogos.Controls) if (c.Size != Cartao) c.Size = Cartao; }

    // O mais recente vem escolhido.
    public void MostrarJogos()
    {
        jogos.SuspendLayout();
        foreach (var velho in jogos.Controls.OfType<RadioButton>().ToList()) { dica.SetToolTip(velho, null); velho.Image.Dispose(); velho.Dispose(); } // também tira do quadro
        var lista = Sistema.Jogos();
        for (int i = 0; i < lista.Count; i++)
        {
            string arquivo = lista[i], nome = Path.GetFileNameWithoutExtension(arquivo);
            bool existe = File.Exists(arquivo);
            var c = Visual.Cartao(existe ? nome : nome + " (não encontrado)", Sistema.Icone(arquivo), Cartao);
            c.Tag = arquivo;
            c.Font = jogos.Controls[jogos.Controls.Count - 1].Font;
            if (!existe) c.ForeColor = Visual.Apagado;
            c.Checked = i == 0;
            dica.SetToolTip(c, arquivo);
            c.CheckedChanged += (s, e) => { if (c.Checked) MostrarTela(); };
            jogos.Controls.Add(c);
            jogos.Controls.SetChildIndex(c, i);
        }
        jogos.ResumeLayout();
        MostrarTela();
    }

    void MostrarTela()
    {
        string arquivo = JogoEscolhido;
        var tela = Sistema.TelaDoJogo(arquivo ?? "").Split('|');
        mostrandoTela = true;
        resolucao.SelectedIndex = Math.Max(0, resolucao.Items.IndexOf(tela[0]));
        cheia.Checked = tela.Contains("cheia");
        resolucao.Enabled = cheia.Enabled = esquecer.Enabled = arquivo != null;
        mostrandoTela = false;
    }

    // Reabre a área de trabalho e só depois desliga o turbo: recusar o administrador não pode deixar a tela vazia.
    public async Task<string> SairDoJogo()
    {
        string aviso = AvisoReiniciar;
        try
        {
            bool jogando = Sistema.ModoJogo; // o botão também aparece se o Explorer parar por outro motivo
            string resumo = "";
            try { if (jogando) resumo = "\n\n" + (Sistema.FecharPartida() + "\n" + Sistema.ResumoPrioridade()).Trim() + "\n\n" + avisoJogo; }
            catch (Exception) { } // o resumo não pode impedir a área de trabalho de voltar
            avisoJogo = "";
            string falhas = Sistema.EncerrarModoJogo();
            if (!await Task.Run((Func<bool>)Sistema.AbrirAreaDeTrabalho)) return aviso;
            aviso = "Área de trabalho de volta." + (falhas == "" ? "" : "\n\nNem tudo voltou ao normal: " + falhas + "\nReinicie o PC para completar.\n\n");
            if (jogando && Sistema.TurboLigado) aviso += " " + await Task.Run((Func<string>)Sistema.DesligarTurbo);
            return aviso + resumo.TrimEnd();
        }
        catch (Exception x)
        {
            return aviso + (aviso == AvisoReiniciar ? "" : "\n\nO MODO TURBO CONTINUA LIGADO. Para encerrar, abra \"Jogo e turbo\", escolha \"Modo turbo\" e clique em \"Encerrar Modo Turbo\".") + "\n\n" + x.Message;
        }
    }

    string AdicionarJogo()
    {
        using (var d = new OpenFileDialog { Title = "Escolha o jogo, o app ou o atalho dele", Filter = "Jogo, app ou atalho|*.exe;*.lnk;*.url", CheckFileExists = true, DereferenceLinks = false })
        {
            if (d.ShowDialog(this) != DialogResult.OK) return null;
            Sistema.LembrarJogo(d.FileName);
            MostrarJogos();
            return d.FileName;
        }
    }

    async Task<string> AlternarTurbo()
    {
        if (Sistema.TurboLigado) return ConfirmarFim(this) ? await Task.Run((Func<string>)Sistema.DesligarTurbo) : null;
        var jogosAbertos = await Task.Run((Func<string[]>)Sistema.JogosEmUso);
        var apps = await Task.Run(() => Sistema.AbertosTurbo(jogosAbertos));
        var servicos = await Task.Run(() => Sistema.ServicosTurbo());
        if (MessageBox.Show(this, "SALVE SEU TRABALHO. O modo turbo vai:\n\n• Fechar: " + string.Join(", ", apps.Select(i => i.Nome)) + TextoExcecoes(jogosAbertos)
            + "\n\n• Parar os serviços: " + string.Join(", ", servicos) + "\n   (voltam ao desligar o turbo ou reiniciar)"
            + AvisoReabertos
            + "\n\n• Ligar o Desempenho Máximo, sem animações\n\n• Medir o PC antes e depois, por alguns segundos\n\nContinuar?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes)
            return await Task.Run(() => Sistema.ComResultado(jogosAbertos.Length == 0, () => Sistema.LigarTurbo(apps, false, jogosAbertos)));
        return null;
    }

    const string AvisoReabertos = "\n\nEnquanto o modo estiver ligado, o que foi fechado e tentar voltar é fechado de novo, mesmo se você abrir. Para usar um deles, marque na lista antes.";

    static string TextoExcecoes(params string[] jogos)
    {
        var nomes = jogos.Union(Sistema.Excecoes(), StringComparer.OrdinalIgnoreCase).ToArray();
        return nomes.Length == 0 ? "" : "\n\nContinuam abertos: " + string.Join(", ", nomes);
    }

    public async Task<string> Jogar(string exe, string aberto = null)
    {
        if (aberto == null && !File.Exists(exe)) return "O app ou jogo não está mais aqui:\n" + exe + "\n\nTire da lista e adicione de novo.";
        var tela = Sistema.TelaDoJogo(exe).Split('|');
        bool abrir = false;
        if (aberto == null) aberto = Sistema.JogoJaAberto(exe) ?? Sistema.JogoPeloAtalho(exe, out abrir);
        var continua = aberto == null ? new string[0] : new[] { aberto };
        var apps = await Task.Run(() => Sistema.AbertosTurbo(continua));
        if (MessageBox.Show(this, "SALVE TUDO ANTES. Estes programas serão fechados À FORÇA, e o que não foi salvo será perdido:\n"
            + string.Join(", ", apps.Select(i => i.Nome)) + TextoExcecoes(continua) + "\n\nJogo: " + exe + (aberto == null || abrir ? "" : " (já está aberto e continua)")
            + (tela[0] == "" ? "" : "\nResolução: " + tela[0] + " (a sua volta ao encerrar" + (aberto == null ? "" : "; com o jogo já aberto, ele pode não aceitar") + ")") + (tela.Contains("cheia") ? "\nTela cheia, se o jogo permitir" : "")
            + "\n\nAté você clicar em \"Encerrar Modo Turbo\", ficam parados: área de trabalho, barra de tarefas, Windows Update, downloads, pesquisa, impressora e atualizadores do Office e dos navegadores."
            + AvisoReabertos
            + "\n\nSe a tela não voltar, reinicie o PC (Ctrl+Alt+Del, botão de energia).\n\nJá salvou tudo?",
            Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return null;
        return await TentarJogo(() => Sistema.Jogar(exe, apps, aberto, abrir));
    }

    public async Task<string> TentarJogo(Func<string> jogar)
    {
        try { avisoJogo = await Task.Run(jogar); }
        catch (Exception x)
        {
            // Atalho quebrado, por exemplo: o jogo não abriu, mas o turbo já tinha ligado.
            if (!Sistema.TurboLigado) throw;
            // 1223 = "cancelada pelo usuário": o Windows diz isso também quando o atalho aponta para um jogo que não existe mais.
            var w = x as System.ComponentModel.Win32Exception;
            string motivo = w != null && w.NativeErrorCode == 1223 ? "o pedido de administrador foi recusado ou o atalho do jogo está quebrado." : x.Message;
            return "O modo jogo não ligou: " + motivo + "\n\nO Modo Turbo continua ligado. Para encerrar, abra \"Jogo e turbo\", escolha \"Modo turbo\" e clique em \"Encerrar Modo Turbo\".";
        }
        return null; // o resumo aparece ao reativar a área de trabalho, para não cobrir o jogo
    }

    void MostrarEnergia()
    {
        bool ligado = Sistema.TurboLigado;
        bool encerrar = ligado && !jogo.Checked;
        turbo.Tag = encerrar ? Visual.Vermelho : Visual.Azul;
        turbo.Image = encerrar ? desligar : null;
        turbo.Text = jogo.Checked ? "Abrir em modo jogo" : ligado ? TextoVoltar : "Ligar modo turbo";
        estado.Text = ligado ? "● Turbo ligado" : "● Turbo desligado";
        estado.ForeColor = ligado ? Visual.Verde : Visual.Cinza;
        observacao.Text = jogo.Checked ? SobreJogo : SobreTurbo;
        energia.Checked = Sistema.DesempenhoMaximoAtivo();
        Bandeja.Text = ligado ? "Otimizador: modo turbo ligado" : "Otimizador";
    }

    void MostrarMemoria() { memoria.Text = Sistema.Economizando ? "Modo turbo: informações pausadas" : Sistema.Memoria(); }

    void Avisar(string texto) { MessageBox.Show(this, texto, Text, MessageBoxButtons.OK, MessageBoxIcon.Information); }

    // Com muitos itens, a mensagem ficaria mais alta que a tela e esconderia os botões.
    public static string Resumir(List<string> linhas)
    {
        return string.Join("\n", linhas.Take(12)) + (linhas.Count > 12 ? "\n\n... e mais " + (linhas.Count - 12) + ". Veja todos na lista." : "");
    }

    // Cobre a lista da aba enquanto ela é lida ou a ação dela roda.
    void TelaDeEspera(Pagina p)
    {
        var tela = new TableLayoutPanel { Dock = DockStyle.Fill, Visible = false, RowCount = 4 };
        tela.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        tela.RowStyles.Add(new RowStyle());
        tela.RowStyles.Add(new RowStyle());
        tela.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        p.TextoEspera = new Label { AutoSize = true, Anchor = AnchorStyles.None, TextAlign = ContentAlignment.MiddleCenter, Font = new Font(Font.FontFamily, 14) };
        tela.Controls.Add(p.TextoEspera, 0, 1);
        tela.Controls.Add(new ProgressBar { Style = ProgressBarStyle.Marquee, Width = DeviceDpi * 4, Anchor = AnchorStyles.None, Margin = new Padding(DeviceDpi / 6), AccessibleName = "Em andamento" }, 0, 2);
        p.Lista.Parent.Controls.Add(tela);
        tela.BringToFront();
        p.Espera = tela;
    }

    // Quadro de texto embaixo da lista: o resumo, ou a explicação da linha selecionada.
    void Quadro(Pagina p, string nome, Func<List<Item>, string> resumo, Func<Item, string> explicar, double altura = 1.5)
    {
        var texto = new TextBox { Dock = DockStyle.Bottom, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Height = (int)(DeviceDpi * altura), AccessibleName = nome };
        p.Lista.Parent.Controls.Add(texto);
        p.AoLer = () =>
        {
            string novo = p.Lista.SelectedItems.Count == 0 ? resumo(p.Todos) : explicar((Item)p.Lista.SelectedItems[0].Tag);
            if (texto.Text != novo) texto.Text = novo; // só se mudou, para não voltar a rolagem ao topo
        };
        p.Lista.SelectedIndexChanged += (s, e) => p.AoLer();
    }

    // Ao lado da lista: a tabela de antes e depois e o FPS das partidas.
    void QuadroResultado(Pagina p)
    {
        var pagina = p.Lista.Parent;
        var lado = new Panel { Dock = DockStyle.Right, BackColor = Visual.Fundo, Padding = new Padding(14, 10, 14, 10), AccessibleName = "Resultado" };
        var pequena = new Font(Font.FontFamily, 9);
        Func<string, Label> titulo = t => new Label { Text = t, Dock = DockStyle.Top, Height = DeviceDpi / 4, Font = new Font(Font, FontStyle.Bold), ForeColor = Visual.Texto };
        var quando = new Label { Dock = DockStyle.Top, Height = DeviceDpi / 2, Font = pequena, ForeColor = Visual.Cinza };
        var tabela = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 4, Font = pequena, Padding = new Padding(0, 0, 0, 10), AccessibleName = "Antes e depois" };
        tabela.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 3; i++) tabela.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var fps = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, BorderStyle = BorderStyle.None, BackColor = Visual.Fundo, ForeColor = Visual.Texto, Font = pequena, AccessibleName = "FPS das partidas" };
        lado.Controls.AddRange(new Control[] { fps, titulo("FPS nas suas partidas"), tabela, quando, titulo("Antes e depois do turbo") }); // o último fica em cima
        Visual.Contorno(lado);
        pagina.Controls.Add(lado);
        pagina.Controls.SetChildIndex(lado, pagina.Controls.IndexOf(p.Rodape) + 1);
        var folga = new Panel { Dock = DockStyle.Right, Width = DeviceDpi / 8 };
        pagina.Controls.Add(folga);
        pagina.Controls.SetChildIndex(folga, pagina.Controls.IndexOf(lado));
        Action medir = () => lado.Width = Math.Min(DeviceDpi * 17 / 4, pagina.Width * 3 / 8);
        pagina.Resize += (s, e) => medir();
        medir();
        // A barra de rolagem só aparece quando falta espaço.
        Action rolagem = () =>
        {
            var barra = TextRenderer.MeasureText(fps.Text, fps.Font, new Size(Math.Max(1, fps.Width - 8), 0), TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl).Height > fps.Height ? ScrollBars.Vertical : ScrollBars.None;
            if (fps.ScrollBars != barra) fps.ScrollBars = barra;
        };
        fps.SizeChanged += (s, e) => rolagem();
        string mostrado = null;
        p.AoLer = () =>
        {
            string novo = Sistema.ResumoResultado(), texto = Sistema.TextoFps(), data;
            if (fps.Text != texto) { fps.Text = texto; rolagem(); }
            if (novo == mostrado) return;
            mostrado = novo;
            var medidas = Sistema.Medidas(out data);
            quando.Text = medidas.Count == 0 ? "Ligue o turbo: o PC é medido antes e depois, e a diferença aparece aqui." : "Medido em " + data;
            quando.Height = medidas.Count == 0 ? DeviceDpi / 2 : DeviceDpi / 4;
            tabela.SuspendLayout();
            foreach (var velho in tabela.Controls.Cast<Control>().ToList()) velho.Dispose();
            int linha = 0;
            Action<string, int, Color> celula = (t, coluna, cor) => tabela.Controls.Add(new Label { Text = t, AutoSize = true, ForeColor = cor, Anchor = coluna == 0 ? AnchorStyles.Left : AnchorStyles.Right, Margin = new Padding(0, 4, coluna == 3 ? 0 : 10, 4) }, coluna, linha);
            if (medidas.Count > 0) { celula("Antes", 1, Visual.Cinza); celula("Depois", 2, Visual.Cinza); }
            foreach (var m in medidas)
            {
                linha++;
                var cor = m.Ganho > 0 ? Visual.Verde : m.Ganho < 0 ? Visual.Vermelho : Visual.Cinza;
                celula(m.Nome, 0, Visual.Texto);
                celula(m.Antes, 1, Visual.Cinza);
                celula(m.Depois, 2, cor);
                celula(m.Mudanca, 3, cor);
            }
            tabela.ResumeLayout();
        };
    }

    // O que você marca fica salvo e já vem marcado da próxima vez.
    static void Lembrar(Pagina p, string arquivo)
    {
        var antes = p.AoLer; // o quadro da tela, se houver
        p.AoLer = () =>
        {
            if (antes != null) antes();
            var nomes = Sistema.LerLinhas(arquivo);
            foreach (ListViewItem l in p.Lista.Items) if (!l.Checked && nomes.Contains(l.Text)) l.Checked = true;
        };
        p.Lista.ItemChecked += (s, e) =>
        {
            if (p.Enchendo) return;
            var nome = new[] { e.Item.Text };
            var nomes = Sistema.LerLinhas(arquivo);
            Sistema.SalvarLinhas(arquivo, e.Item.Checked ? nomes.Union(nome) : nomes.Except(nome));
        };
    }

    Pagina Aba(string titulo, string frase, string[] colunas, string acao, Func<List<Item>> listar, string confirmar, Func<List<Item>, string> executar)
    {
        var lista = new ListaSuave { Dock = DockStyle.Fill, View = View.Details, CheckBoxes = true, FullRowSelect = true, ShowItemToolTips = true, BorderStyle = BorderStyle.None, AccessibleName = titulo };
        for (int i = 0; i < colunas.Length; i++) lista.Columns.Add(colunas[i], (int)(DeviceDpi * (i == 0 ? 3.1 : i == 1 ? 1.1 : 3.4)));
        Action ajustar = () => lista.Columns[colunas.Length - 1].Width = Math.Max(DeviceDpi, lista.Width - SystemInformation.VerticalScrollBarWidth - lista.Columns.Cast<ColumnHeader>().Take(colunas.Length - 1).Sum(c => c.Width)); // a última coluna ocupa o que sobra, já com lugar para a barra de rolagem
        // Ao diminuir, o Windows às vezes deixa uma barra horizontal que já não serve; mexer na coluna depois disso o faz recalcular.
        Action conferir = () => { if (lista.IsDisposed || !lista.BarraSobrando) return; lista.Columns[colunas.Length - 1].Width--; ajustar(); };
        lista.Resize += (s, e) => { ajustar(); if (lista.IsHandleCreated) lista.BeginInvoke(conferir); };
        var rodape = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(0, 4, 0, 4) };
        var p = new Pagina { Lista = lista, Rodape = rodape };
        var pagina = new TabPage(titulo) { Tag = p, BackColor = Color.White };
        pagina.Controls.Add(lista);
        pagina.Controls.Add(rodape);
        pagina.Controls.Add(new Label { Dock = DockStyle.Top, Height = DeviceDpi / 3, Text = frase, ForeColor = Visual.Cinza });
        pagina.Controls.Add(new Label { Dock = DockStyle.Top, Height = DeviceDpi * 3 / 8, Text = titulo, Font = new Font(Font.FontFamily, 14, FontStyle.Bold) });
        TelaDeEspera(p);
        abas.TabPages.Add(pagina);

        // Muda só o que mudou: as marcas, a linha selecionada e a rolagem ficam como estão.
        Action<List<Item>> preencher = novos =>
        {
            p.Enchendo = true;
            try
            {
                var vezes = new Dictionary<string, int>(); // nomes podem se repetir (dois discos)
                Func<Item, string> chave = i => { int n; string k = i.Nome + "|" + i.Chave; vezes.TryGetValue(k, out n); vezes[k] = n + 1; return k + "|" + n; };
                var sobras = lista.Items.Cast<ListViewItem>().ToDictionary(l => chave((Item)l.Tag));
                vezes.Clear();
                for (int i = 0; i < novos.Count; i++)
                {
                    var item = novos[i];
                    var textos = new[] { item.Nome, item.Status, item.Aviso, item.Uso, item.Detalhe, item.Extra }.Where(c => c != null).Take(colunas.Length).ToArray();
                    string k = chave(item), dica = item.Nome + "\n" + item.Detalhe + "\n" + item.Extra;
                    ListViewItem l;
                    if (sobras.TryGetValue(k, out l)) sobras.Remove(k);
                    else l = lista.Items.Insert(Math.Min(i, lista.Items.Count), new ListViewItem(textos));
                    for (int c = 0; c < textos.Length; c++) if (l.SubItems[c].Text != textos[c]) l.SubItems[c].Text = textos[c];
                    if (l.ToolTipText != dica) l.ToolTipText = dica;
                    l.Tag = item;
                }
                foreach (var l in sobras.Values) l.Remove();
                ajustar();
                if (p.AoLer != null) p.AoLer();
            }
            finally { p.Enchendo = false; }
        };
        p.Renovar = async () =>
        {
            if (p.Renovando || !lista.Enabled) return;
            p.Renovando = true;
            int versao = p.Versao;
            try
            {
                var novos = await Task.Run(listar);
                if (versao == p.Versao && !IsDisposed) preencher(novos);
            }
            catch (Exception) { } // fica a leitura anterior; a próxima volta tenta de novo
            p.LidaEm = DateTime.Now;
            p.Renovando = false;
        };
        Func<Func<string>, Task> rodar = async tarefa =>
        {
            const string carregando = "Carregando informações, aguarde...";
            p.Ocupada = tarefa != null;
            p.Versao++; // uma atualização automática em andamento perde a vez
            p.TextoEspera.Text = tarefa == null ? carregando : p.Andamento;
            lista.Enabled = rodape.Enabled = false; // as outras abas continuam livres
            p.Espera.Visible = true;
            string mensagem = "";
            try
            {
                if (tarefa != null) mensagem = await Task.Run(tarefa);
            }
            catch (Exception x) { mensagem = x.Message; }
            p.TextoEspera.Text = carregando;
            try
            {
                var novos = await Task.Run(listar);
                p.Enchendo = true;
                lista.Items.Clear();
                preencher(novos);
            }
            catch (Exception x) { mensagem = (mensagem + "\n" + x.Message).Trim(); }
            p.Enchendo = false;
            p.LidaEm = DateTime.Now;
            p.Espera.Visible = false;
            lista.Enabled = rodape.Enabled = true;
            p.Ocupada = false;
            if (mensagem != "") Avisar(mensagem);
        };
        p.Rodar = rodar;
        p.Executar = async itens =>
        {
            if (itens.Count == 0) { Avisar("Marque pelo menos um item."); return; }
            var linhas = itens.Select(i => "• " + i.Nome + (i.Extra == "" ? "" : ": " + i.Extra) + (i.Aviso != null && i.Aviso.StartsWith("⚠") ? " (" + i.Aviso + ")" : ""));
            if (confirmar != null && MessageBox.Show(this, confirmar + "\n\n" + Resumir(linhas.ToList()), Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            await rodar(() => executar(itens));
        };
        if (acao != null) p.Botao(acao, () => p.Executar(p.Marcados), true);
        // Cada aba só é lida quando aparece: abre mais rápido e não pesa se o vigia reabrir durante o jogo.
        bool lida = false;
        pagina.VisibleChanged += async (s, e) =>
        {
            if (!pagina.Visible) return;
            if (lida) { if (p.Intervalo >= 0 && p.Idade > 5) await p.Renovar(); return; }
            lida = true;
            await rodar(null);
        };
        return p;
    }
}

// Desenha fora da tela e mostra pronto: a linha que muda não pisca.
class ListaSuave : ListView
{
    [DllImport("user32.dll")]
    static extern int GetWindowLongW(IntPtr janela, int campo);
    public ListaSuave() { DoubleBuffered = true; }
    // Barra horizontal na tela com todas as colunas cabendo.
    public bool BarraSobrando { get { return (GetWindowLongW(Handle, -16) & 0x100000) != 0 && Columns.Cast<ColumnHeader>().Sum(c => c.Width) <= ClientSize.Width; } }
}

class Pagina
{
    public ListView Lista;
    public FlowLayoutPanel Rodape;
    public Control Espera; // cobre a lista durante a leitura ou a ação
    public Label TextoEspera;
    public string Andamento = "Em andamento, aguarde...\nVocê pode usar as outras telas."; // texto durante a ação
    public bool Ocupada, Renovando, Enchendo; // Enchendo: a lista está sendo preenchida, não é o usuário marcando
    public int Intervalo, Versao; // segundos entre as atualizações automáticas; 0 = só ao voltar para a tela, -1 = nunca
    public DateTime LidaEm;
    public double Idade { get { return (DateTime.Now - LidaEm).TotalSeconds; } }
    public Func<Task> Renovar; // relê sem cobrir a tela
    public Action<List<Item>> Executar;
    public Action AoLer; // depois de preencher a lista
    public Func<Func<string>, Task> Rodar; // null só atualiza a lista
    public List<Item> Todos { get { return Lista.Items.Cast<ListViewItem>().Select(l => (Item)l.Tag).ToList(); } }
    public List<Item> Marcados { get { return Lista.CheckedItems.Cast<ListViewItem>().Select(l => (Item)l.Tag).ToList(); } }

    public void Botao(string texto, Action clique, bool principal = false)
    {
        var b = Visual.Botao(new Button { Text = texto, AutoSize = true }, principal);
        b.Click += (s, e) => clique();
        Rodape.Controls.Add(b);
    }
}

static class Programa
{
    [DllImport("user32.dll")]
    static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")]
    static extern bool AllowSetForegroundWindow(int processo);
    [DllImport("user32.dll")]
    static extern bool PostMessageW(IntPtr janela, int mensagem, IntPtr w, IntPtr l);

    [STAThread]
    static void Main(string[] args)
    {
        if (args.Length == 2 && args[0] == "--lancar-vigia") { Process.Start(new ProcessStartInfo(Application.ExecutablePath, "--vigia " + args[1]) { UseShellExecute = false }); return; }
        if (args.Length == 2 && args[0] == "--vigia") { Sistema.Vigia(int.Parse(args[1])); return; }
        if (args.Length == 2 && args[0] == "--servicos") { Sistema.GuardarServicos(args[1]); return; }
        if (args.Length == 1 && args[0] == "--simular") { Environment.ExitCode = Sistema.ServirSimulacao(); return; }
        if (args.Length == 2 && args[0] == "--fps") { Environment.ExitCode = Sistema.ServirFps(int.Parse(args[1])); return; }
        if (args.Length == 4 && args[0] == "--temperatura") { Environment.ExitCode = Sistema.ServirTemperatura(int.Parse(args[1]), args[2], args[3]); return; }
        SetProcessDPIAware();
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.ThreadException += (s, e) => MessageBox.Show(e.Exception.Message, "Otimizador", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        if (!Sistema.EsteCompativel)
        {
            MessageBox.Show("O Otimizador precisa do Windows 10 (1809 ou mais novo) ou 11.\n\nEste PC tem: " + Sistema.EsteWindows + ".\n\nNada foi alterado.", "Otimizador", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        if (Sistema.SoltarDeOutro()) return;
        bool unica;
        using (new Mutex(true, Sistema.NomeJanela, out unica))
        {
            if (unica) { Application.Run(new Janela()); return; }
            // Já aberto: pede para a janela que existe aparecer, mesmo escondida perto do relógio.
            AllowSetForegroundWindow(-1);
            PostMessageW((IntPtr)0xFFFF, Janela.PedidoAbrir, IntPtr.Zero, IntPtr.Zero); // para todas; só o Otimizador conhece a mensagem
        }
    }
}

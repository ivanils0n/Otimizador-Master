// Modo jogo: para o Windows Explorer (explorer.exe: área de trabalho, barra de tarefas e pastas) e só o abre de novo quando o usuário pede.
// Enquanto ele está ligado, um segundo processo ("vigia") reabre o Otimizador se alguém o encerrar.
// Nada é gravado no registro nem na inicialização: reiniciar o PC sempre encerra tudo isso.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

static partial class Sistema
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr FindWindow(string classe, string titulo);

    [DllImport("user32.dll")]
    static extern void SwitchToThisWindow(IntPtr janela, bool altTab);

    // ---------- Área de trabalho ----------

    public static bool AreaDeTrabalhoAberta { get { return FindWindow("Shell_TrayWnd", null) != IntPtr.Zero; } }

    static readonly string[] PartesDoExplorer = { "SystemSettings", "StartMenuExperienceHost", "SearchHost", "ShellExperienceHost", "AppActions", "CrossDeviceResume", "Widgets", "WidgetService", "splwow64" };

    static void FecharAreaDeTrabalho()
    {
        // taskkill encerra com código 1; com Process.Kill o Windows entende como falha e reabre o explorer.
        string saida;
        foreach (var p in Processos("explorer")) Executar("taskkill.exe", "/f /pid " + p.Id, out saida);
        // Configurações, menu Iniciar, pesquisa, painéis da barra e auxiliares: sem o explorer não servem para nada. Voltam sozinhos com ele.
        LembrarFechados(PartesDoExplorer.Where(n => Processos(n).Count > 0));
        foreach (var p in PartesDoExplorer.SelectMany(Processos)) Executar("taskkill.exe", "/f /pid " + p.Id, out saida);
    }

    public static bool AbrirAreaDeTrabalho()
    {
        for (int tentativa = 0; tentativa < 2; tentativa++)
        {
            // Com a área de trabalho já aberta, iniciar o explorer só abriria uma janela de pasta.
            if (AreaDeTrabalhoAberta) return true;
            Process.Start(Path.Combine(PastaWindows, "explorer.exe"));
            for (int i = 0; i < 40 && !AreaDeTrabalhoAberta; i++) Thread.Sleep(250);
        }
        return AreaDeTrabalhoAberta;
    }

    // ---------- Jogos recentes ----------

    // Uma linha por jogo, do mais recente para o mais antigo, sem repetir, até cinco: arquivo|resolução|cheia. As duas últimas podem faltar.
    static List<string> LinhasJogos() { return LerLinhas("jogos.txt").Where(x => x.Trim() != "").GroupBy(x => x.Split('|')[0], StringComparer.OrdinalIgnoreCase).Select(g => g.First()).Take(5).ToList(); }
    static bool Mesmo(string linha, string arquivo) { return linha.Split('|')[0].Equals(arquivo, StringComparison.OrdinalIgnoreCase); }

    public static List<string> Jogos() { return LinhasJogos().Select(x => x.Split('|')[0]).ToList(); }

    // "resolução|cheia", "resolução|" ou vazio.
    public static string TelaDoJogo(string arquivo)
    {
        string linha = LinhasJogos().FirstOrDefault(x => Mesmo(x, arquivo)) ?? "";
        return linha.Contains("|") ? linha.Substring(linha.IndexOf('|') + 1) : "";
    }

    public static void GuardarTela(string arquivo, string resolucao, bool cheia) { SalvarLinhas("jogos.txt", LinhasJogos().Select(x => Mesmo(x, arquivo) ? arquivo + "|" + resolucao + "|" + (cheia ? "cheia" : "") : x)); }

    public static void LembrarJogo(string arquivo) { SalvarLinhas("jogos.txt", new[] { arquivo + "|" + TelaDoJogo(arquivo) }.Concat(LinhasJogos().Where(x => !Mesmo(x, arquivo))).Take(5)); }

    public static void EsquecerJogo(string arquivo) { SalvarLinhas("jogos.txt", LinhasJogos().Where(x => !Mesmo(x, arquivo))); }

    // ---------- Jogo que já está aberto ----------

    static int emTela;
    static string nomeEmTela;

    // Guarda o último programa visto em tela cheia: ao clicar no ícone perto do relógio, ele já saiu da frente.
    public static void NotarTelaCheia(IntPtr janela)
    {
        int id;
        if (GetWindowThreadProcessId(janela, out id) == 0 || id == emTela || !Encheu(janela, Screen.FromHandle(janela).Bounds)) return;
        try
        {
            using (var p = Process.GetProcessById(id))
                if (PodeSerJogo(p) && !Regex.IsMatch(p.ProcessName, Navegadores, RegexOptions.IgnoreCase)) { emTela = id; nomeEmTela = p.ProcessName; }
        }
        catch (ArgumentException) { } // fechou agora
        catch (InvalidOperationException) { }
    }
    public static void NotarTelaCheia() { NotarTelaCheia(GetForegroundWindow()); }

    // Jogo protegido por anti-cheat não deixa ler o caminho, mas também é jogo.
    static bool PodeSerJogo(Process p)
    {
        return p.ProcessName != EsteNome && (Caminho(p) == null ? !Regex.IsMatch(p.ProcessName, "^(Taskmgr|mmc|regedit|explorer)$", RegexOptions.IgnoreCase) : DoUsuario(p))
            && !Essencial(p.ProcessName) && !Regex.IsMatch(p.ProcessName, Lancadores, RegexOptions.IgnoreCase);
    }

    // O que o turbo não pode fechar: o último em tela cheia e os jogos da sua lista que estão abertos.
    public static string[] JogosEmUso()
    {
        var lista = NomesDosJogos();
        return Processos(null).Where(p => p.Id == emTela && p.ProcessName == nomeEmTela || lista.Contains(p.ProcessName) && p.MainWindowHandle != IntPtr.Zero && PodeSerJogo(p)).Select(p => p.ProcessName).Distinct().ToArray();
    }

    // Programas com janela, para escolher qual é o jogo. O que estava em tela cheia vem primeiro.
    public static List<Item> ProgramasAbertos()
    {
        return Processos(null).Where(p => p.MainWindowHandle != IntPtr.Zero && p.MainWindowTitle != "" && PodeSerJogo(p)).OrderByDescending(p => p.Id == emTela).ThenBy(p => p.ProcessName)
            .GroupBy(p => p.ProcessName).Select(g => g.First()).Take(12).Select(p => new Item { Nome = p.ProcessName, Exe = Caminho(p) ?? p.ProcessName, Detalhe = p.MainWindowTitle }).ToList();
    }

    // Nome do processo se o jogo já está aberto, ou null. Atalho com parâmetros abre por um launcher: não dá para saber.
    public static string JogoJaAberto(string arquivo)
    {
        if (arquivo.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            var atalho = LerAtalho(arquivo);
            if (atalho[1] != "") return null;
            arquivo = atalho[0];
        }
        if (!arquivo.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return null;
        return Processos(Path.GetFileNameWithoutExtension(arquivo)).Where(p => p.MainWindowHandle != IntPtr.Zero && PodeSerJogo(p) && arquivo.Equals(Caminho(p) ?? arquivo, StringComparison.OrdinalIgnoreCase)).Select(p => p.ProcessName).FirstOrDefault();
    }

    // Aberto por outro programa (um navegador, por exemplo), o Otimizador pode ser encerrado junto quando o turbo fechar esse programa.
    public static bool AbertoPorOutro(int id)
    {
        var porId = FotoProcessos().GroupBy(e => e.Id).ToDictionary(g => g.Key, g => g.First());
        EntradaProcesso eu, pai;
        for (int i = 0; i < 20 && porId.TryGetValue(id, out eu) && porId.TryGetValue(eu.Pai, out pai) && AbertoAntes(pai.Id, id); i++, id = pai.Id)
        {
            if (pai.Exe.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase)) return false;
            try { using (var p = Process.GetProcessById(pai.Id)) if (DoUsuario(p)) return true; } catch (ArgumentException) { return false; } // fechou agora
        }
        return false;
    }

    // Pede ao Explorer, que o turbo não fecha, para abrir de novo. false = continua neste processo mesmo.
    public static bool SoltarDeOutro()
    {
        try
        {
            // Como administrador, reabrir perderia a permissão.
            bool admin = new System.Security.Principal.WindowsPrincipal(System.Security.Principal.WindowsIdentity.GetCurrent()).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
            if (admin || !AreaDeTrabalhoAberta || !AbertoPorOutro(Process.GetCurrentProcess().Id)) return false;
            Process.Start(Path.Combine(PastaWindows, "explorer.exe"), "\"" + Application.ExecutablePath + "\"");
            return true;
        }
        catch (Exception) { return false; }
    }

    // ---------- Modo jogo ----------

    public static bool ModoJogo { get { return File.Exists(Dados("modojogo.txt")); } }
    public static void EncerrarModoJogo() { Apagar("modojogo.txt"); RestaurarPrioridades(); DevolverJanelas(); RestaurarResolucao(); }

    // Reaberto pelo vigia: o Windows desfaz a troca de resolução quando quem a pediu é encerrado.
    public static void RetomarResolucao() { MudarResolucao(TelaDoJogo(JogoAberto).Split('|')[0]); }

    // Abre o próprio atalho, para manter os parâmetros e a opção "executar como administrador" dele.
    public static void AbrirArquivo(string arquivo) { Process.Start(new ProcessStartInfo(arquivo) { WorkingDirectory = Path.GetDirectoryName(arquivo), UseShellExecute = true }); }

    // "aberto": nome do processo do jogo, se ele já está aberto e só precisa continuar.
    public static string Jogar(string arquivo, List<Item> apps, string aberto = null)
    {
        string aviso = LigarTurbo(apps, true, aberto == null ? new string[0] : new[] { aberto });

        RestaurarPrioridades(); // sobra de uma vez anterior, se houver
        if (aberto != null) foreach (var p in Processos(aberto)) Priorizar(p, "jogo"); // antes dos outros, para não descer junto
        PriorizarAbertos();
        // Abre o jogo antes de fechar a área de trabalho: se ele não abrir, nada some da tela.
        // A resolução muda antes, para o jogo já começar nela.
        try
        {
            string recusa = MudarResolucao(TelaDoJogo(arquivo).Split('|')[0]);
            if (recusa != null) aviso += "\n" + recusa;
            if (aberto == null) AbrirArquivo(arquivo);
        }
        catch { RestaurarPrioridades(); RestaurarResolucao(); throw; }
        SalvarLinhas("modojogo.txt", new[] { arquivo });
        try
        {
            if (aberto == null || Jogos().Contains(arquivo, StringComparer.OrdinalIgnoreCase)) LembrarJogo(arquivo);
            LancarVigia();
            FecharAreaDeTrabalho();
            var janela = aberto == null ? IntPtr.Zero : Processos(aberto).Select(p => p.MainWindowHandle).FirstOrDefault(h => h != IntPtr.Zero);
            if (janela != IntPtr.Zero) SwitchToThisWindow(janela, true); // o jogo volta para a frente
        }
        catch { EncerrarModoJogo(); AbrirAreaDeTrabalho(); throw; }
        return aviso;
    }

    // ---------- Vigia ----------

    const string NomeVigia = "Local\\OtimizadorVigia";

    public static bool VigiaAtivo
    {
        get
        {
            Mutex m;
            if (!Mutex.TryOpenExisting(NomeVigia, out m)) return false;
            m.Dispose();
            return true;
        }
    }

    // Um processo intermediário abre o vigia e sai; assim "Finalizar árvore de processos" no Otimizador não leva o vigia junto.
    public static void LancarVigia()
    {
        Process.Start(new ProcessStartInfo(Application.ExecutablePath, "--lancar-vigia " + Process.GetCurrentProcess().Id) { UseShellExecute = false });
    }

    public static void Vigia(int id)
    {
        bool unico;
        using (new Mutex(true, NomeVigia, out unico))
        {
            if (!unico) return;
            Enxugar();
            Process janela;
            try { janela = Process.GetProcessById(id); } catch (ArgumentException) { janela = null; } // já foi encerrado
            Vigiar(janela, () => ModoJogo, () => Process.Start(Application.ExecutablePath), () => { EncerrarModoJogo(); AbrirAreaDeTrabalho(); });
        }
    }

    // Se o Otimizador cair 5 vezes seguidas logo ao abrir, desiste e devolve a área de trabalho, para não deixar o PC preso.
    public static void Vigiar(Process janela, Func<bool> ativo, Func<Process> reabrir, Action desistir)
    {
        int quedas = 0;
        var aberta = Stopwatch.StartNew();
        while (ativo())
        {
            if (janela != null && !janela.WaitForExit(1000)) continue;
            if (!ativo()) return;
            quedas = aberta.Elapsed.TotalSeconds < 5 ? quedas + 1 : 0;
            if (quedas >= 5) { desistir(); return; }
            try { janela = reabrir(); } catch (Exception) { desistir(); return; } // .exe apagado ou bloqueado
            aberta.Restart();
        }
    }
}

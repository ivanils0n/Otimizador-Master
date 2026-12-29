// Modo jogo: para o Windows Explorer (explorer.exe: área de trabalho, barra de tarefas e pastas) e só o abre de novo quando o usuário pede.
// Enquanto ele está ligado, um segundo processo ("vigia") reabre o Otimizador se alguém o encerrar.
// Nada é gravado no registro nem na inicialização: reiniciar o PC sempre encerra tudo isso.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

static partial class Sistema
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr FindWindow(string classe, string titulo);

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

    // ---------- Modo jogo ----------

    public static bool ModoJogo { get { return File.Exists(Dados("modojogo.txt")); } }
    public static void EncerrarModoJogo() { Apagar("modojogo.txt"); RestaurarPrioridades(); DevolverJanelas(); RestaurarResolucao(); }

    // Reaberto pelo vigia: o Windows desfaz a troca de resolução quando quem a pediu é encerrado.
    public static void RetomarResolucao() { MudarResolucao(TelaDoJogo(JogoAberto).Split('|')[0]); }

    // Abre o próprio atalho, para manter os parâmetros e a opção "executar como administrador" dele.
    public static void AbrirArquivo(string arquivo) { Process.Start(new ProcessStartInfo(arquivo) { WorkingDirectory = Path.GetDirectoryName(arquivo), UseShellExecute = true }); }

    public static string Jogar(string arquivo, List<Item> apps)
    {
        string aviso = LigarTurbo(apps, true);

        RestaurarPrioridades(); // sobra de uma vez anterior, se houver
        PriorizarAbertos();
        // Abre o jogo antes de fechar a área de trabalho: se ele não abrir, nada some da tela.
        // A resolução muda antes, para o jogo já começar nela.
        try
        {
            string recusa = MudarResolucao(TelaDoJogo(arquivo).Split('|')[0]);
            if (recusa != null) aviso += "\n" + recusa;
            AbrirArquivo(arquivo);
        }
        catch { RestaurarPrioridades(); RestaurarResolucao(); throw; }
        SalvarLinhas("modojogo.txt", new[] { arquivo });
        try
        {
            LembrarJogo(arquivo);
            LancarVigia();
            FecharAreaDeTrabalho();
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

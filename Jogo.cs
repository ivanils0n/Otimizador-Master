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
    public static extern void SwitchToThisWindow(IntPtr janela, bool altTab);
    [DllImport("user32.dll")]
    static extern bool IsWindowEnabled(IntPtr janela);
    [DllImport("user32.dll")]
    static extern IntPtr GetLastActivePopup(IntPtr janela);

    // Com uma pergunta aberta, a janela fica bloqueada. Traz a pergunta para a frente, porque ela pode estar atrás do jogo. false = não há nenhuma.
    public static bool MostrarPergunta(IntPtr janela)
    {
        if (IsWindowEnabled(janela)) return false;
        SwitchToThisWindow(GetLastActivePopup(janela), true);
        return true;
    }

    // ---------- Área de trabalho ----------

    public static bool AreaDeTrabalhoAberta { get { return FindWindow("Shell_TrayWnd", null) != IntPtr.Zero; } }

    static readonly string[] PartesDoExplorer = { "SystemSettings", "StartMenuExperienceHost", "SearchHost", "ShellExperienceHost", "AppActions", "CrossDeviceResume", "Widgets", "WidgetService", "splwow64" };

    // Devolve quantos MB ela usava.
    static long FecharAreaDeTrabalho()
    {
        var usam = LerAbertos().ToDictionary(a => a.Id, a => a.Memoria);
        long bytes = PartesDoExplorer.Concat(new[] { "explorer" }).SelectMany(Processos).Sum(p => usam.ContainsKey(p.Id) ? usam[p.Id] : 0);
        // taskkill encerra com código 1; com Process.Kill o Windows entende como falha e reabre o explorer.
        string saida;
        foreach (var p in Processos("explorer")) Executar("taskkill.exe", "/f /pid " + p.Id, out saida);
        // Configurações, menu Iniciar, pesquisa, painéis da barra e auxiliares: sem o explorer não servem para nada. Voltam sozinhos com ele.
        LembrarFechados(PartesDoExplorer.Where(n => Processos(n).Count > 0));
        foreach (var p in PartesDoExplorer.SelectMany(Processos)) Executar("taskkill.exe", "/f /pid " + p.Id, out saida);
        return bytes >> 20;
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
    // Um caminho estragado no arquivo impediria o programa de abrir.
    static bool CaminhoValido(string caminho) { return caminho.Trim() != "" && caminho.IndexOfAny(Path.GetInvalidPathChars()) < 0; }
    static List<string> LinhasJogos() { return LerLinhas("jogos.txt").Where(x => CaminhoValido(x.Split('|')[0])).GroupBy(x => x.Split('|')[0], StringComparer.OrdinalIgnoreCase).Select(g => g.First()).Take(5).ToList(); }
    static bool Mesmo(string linha, string arquivo) { return linha.Split('|')[0].Equals(arquivo, StringComparison.OrdinalIgnoreCase); }

    public static List<string> Jogos() { return LinhasJogos().Select(x => x.Split('|')[0]).ToList(); }

    // "resolução|cheia", "resolução|" ou vazio.
    public static string TelaDoJogo(string arquivo)
    {
        string linha = LinhasJogos().FirstOrDefault(x => Mesmo(x, arquivo)) ?? "";
        return linha.Contains("|") ? Regex.Replace(linha.Substring(linha.IndexOf('|') + 1), @", \d+ Hz", "") : ""; // versões antigas guardavam também os Hz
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

    // O .exe que o arquivo escolhido abre, ou null. Atalho com parâmetros abre por um launcher: não dá para saber.
    static string ProgramaDoJogo(string arquivo)
    {
        if (arquivo.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            var atalho = LerAtalho(arquivo);
            if (atalho[1] != "") return null;
            arquivo = atalho[0];
        }
        return arquivo.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? arquivo : null;
    }

    // Nome do processo se o jogo já está aberto, ou null.
    public static string JogoJaAberto(string arquivo)
    {
        arquivo = ProgramaDoJogo(arquivo);
        if (arquivo == null) return null;
        return Processos(Path.GetFileNameWithoutExtension(arquivo)).Where(p => p.MainWindowHandle != IntPtr.Zero && PodeSerJogo(p) && arquivo.Equals(Caminho(p) ?? arquivo, StringComparison.OrdinalIgnoreCase)).Select(p => p.ProcessName).FirstOrDefault();
    }

    // Atalho de loja (.url) ou com parâmetros não diz qual é o processo: vale o que estava em tela cheia.
    // "abrir": não há certeza de que é o mesmo jogo; ele continua aberto e o atalho é aberto também.
    public static string JogoPeloAtalho(string arquivo, out bool abrir)
    {
        abrir = true;
        if (arquivo.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || arquivo.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && LerAtalho(arquivo)[1] == "") return null;
        string nome = Processos(null).Where(p => p.Id == emTela && p.ProcessName == nomeEmTela).Select(p => p.ProcessName).FirstOrDefault();
        abrir = nome == null || !NomesDoJogo(arquivo).Contains(nome);
        return nome;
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

    // ---------- Placa de vídeo do jogo ----------

    // Em PC com duas placas, pede ao Windows a de maior desempenho para o jogo, como em Configurações > Tela > Elementos gráficos.
    const string Placas = @"Software\Microsoft\DirectX\UserGpuPreferences", Placa = "placa.txt"; // programa, valor de antes (vazio = não havia) e o gravado

    public static void PreferirPlaca(string arquivo)
    {
        DevolverPlaca(); // sobra de uma vez anterior, se houver
        arquivo = ProgramaDoJogo(arquivo);
        if (arquivo == null || !File.Exists(arquivo)) return;
        string antes = Ler(Placas, arquivo) as string ?? "";
        if (Regex.IsMatch(antes, "GpuPreference=[12]")) return; // você já escolheu uma placa para ele
        string novo = Regex.Replace(antes, @"GpuPreference=\d+;?", "");
        novo += (novo == "" || novo.EndsWith(";") ? "" : ";") + "GpuPreference=2;";
        SalvarLinhas(Placa, new[] { arquivo, antes, novo });
        Gravar(Placas, arquivo, novo, Microsoft.Win32.RegistryValueKind.String);
    }

    public static void DevolverPlaca()
    {
        var l = LerLinhas(Placa);
        if (l.Length == 3 && l[2].Equals(Ler(Placas, l[0]))) // se você mudou durante o jogo, fica a sua escolha
            if (l[1] != "") Gravar(Placas, l[0], l[1], Microsoft.Win32.RegistryValueKind.String);
            else using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(Placas, true)) k.DeleteValue(l[0], false);
        Apagar(Placa);
    }

    // ---------- Modo jogo ----------

    public static bool ModoJogo { get { return File.Exists(Dados("modojogo.txt")); } }

    // Cada passo por si: a falha de um não pode impedir os outros, nem a volta da área de trabalho. Devolve o que falhou, ou "".
    public static string EncerrarModoJogo()
    {
        var falhas = new List<string>();
        foreach (var passo in new Action[] { () => Apagar("modojogo.txt"), RestaurarPrioridades, DevolverJanelas, RestaurarResolucao, DevolverPlaca })
            try { passo(); } catch (Exception e) { falhas.Add(e.Message); }
        return string.Join("\n", falhas);
    }

    // Reaberto pelo vigia: o Windows desfaz a troca de resolução quando quem a pediu é encerrado.
    public static void RetomarResolucao() { try { MudarResolucao(TelaDoJogo(JogoAberto).Split('|')[0]); } catch (Exception) { } } // sem ela o jogo continua; uma falha aqui impediria o programa de reabrir

    // Abre o próprio atalho, para manter os parâmetros e a opção "executar como administrador" dele.
    public static void AbrirArquivo(string arquivo) { Process.Start(new ProcessStartInfo(arquivo) { WorkingDirectory = Path.GetDirectoryName(arquivo), UseShellExecute = true }); }

    // "aberto": nome do processo do jogo, se ele já está aberto e só precisa continuar. "abrir": abre o arquivo mesmo assim.
    public static string Jogar(string arquivo, List<Item> apps, string aberto = null, bool abrir = false)
    {
        // Com o jogo já aberto, o jogo simulado disputaria o processador com ele.
        string aviso = ComResultado(aberto == null, () =>
        {
            string ligou = LigarTurbo(apps, true, aberto == null ? new string[0] : new[] { aberto });
            RestaurarPrioridades(); // sobra de uma vez anterior, se houver
            if (aberto != null) foreach (var p in Processos(aberto)) Priorizar(p, "jogo"); // antes dos outros, para não descer junto
            PriorizarAbertos();
            return ligou;
        });
        // Abre o jogo antes de fechar a área de trabalho: se ele não abrir, nada some da tela.
        // A resolução muda antes, para o jogo já começar nela.
        try
        {
            string recusa = MudarResolucao(TelaDoJogo(arquivo).Split('|')[0]);
            if (recusa != null) aviso += "\n" + recusa;
            if (aberto == null || abrir)
            {
                try { PreferirPlaca(arquivo); } catch (Exception) { } // é um extra: não impede o jogo de abrir
                AbrirArquivo(arquivo);
            }
        }
        catch { EncerrarModoJogo(); throw; }
        SalvarLinhas("modojogo.txt", new[] { arquivo });
        try
        {
            if (aberto == null || Jogos().Contains(arquivo, StringComparer.OrdinalIgnoreCase)) LembrarJogo(arquivo);
            LancarVigia();
            SalvarLinhas(Resultado, LerLinhas(Resultado).Take(3).Concat(new[] { FecharAreaDeTrabalho().ToString() }));
            var janela = aberto == null ? IntPtr.Zero : Processos(aberto).Select(p => p.MainWindowHandle).FirstOrDefault(h => h != IntPtr.Zero);
            if (janela != IntPtr.Zero) SwitchToThisWindow(janela, true); // o jogo volta para a frente
        }
        catch { EncerrarModoJogo(); AbrirAreaDeTrabalho(); throw; }
        return aviso;
    }

    // O app ou jogo escolhido já tem janela, ou o que o launcher abriu já está na frente.
    public static bool JogoApareceu()
    {
        try { return LerLinhas(Prioridades).Any(l => l.Contains("|jogo|")) || JogoJaAberto(JogoAberto) != null; }
        catch (Exception) { return true; } // atalho que não dá para ler: não prende o aviso
    }

    // ---------- Vigia ----------

    const string NomeVigia = "Local\\OtimizadorVigia";
    public const string NomeJanela = "Local\\OtimizadorJanela";

    static bool Existe(string nome)
    {
        Mutex m;
        if (!Mutex.TryOpenExisting(nome, out m)) return false;
        m.Dispose();
        return true;
    }
    public static bool VigiaAtivo { get { return Existe(NomeVigia); } }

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
            // Encerrar apaga a marca do modo jogo antes de a área de trabalho voltar: se o Otimizador cair nesse meio-tempo, só o vigia pode abri-la.
            for (int i = 0; i < 100 && !AreaDeTrabalhoAberta && Existe(NomeJanela); i++) Thread.Sleep(250);
            AbrirAreaDeTrabalho();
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

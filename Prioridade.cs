// Prioridade no modo jogo: o jogo sobe, os outros programas abertos descem, e tudo volta ao original na saída.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

static partial class Sistema
{
    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(IntPtr janela, out int id);
    [DllImport("gdi32.dll")]
    static extern int D3DKMTSetProcessSchedulingPriorityClass(IntPtr processo, int classe);
    [DllImport("gdi32.dll")]
    static extern int D3DKMTGetProcessSchedulingPriorityClass(IntPtr processo, out int classe);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetProcessInformation(IntPtr processo, int tipo, ref int valor, int tamanho);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetProcessInformation(IntPtr processo, int tipo, int[] valores, int tamanho);
    [DllImport("kernel32.dll")]
    static extern bool GetProcessInformation(IntPtr processo, int tipo, [In, Out] int[] valores, int tamanho);

    // Uma linha por processo mudado: id|início|CPU original|vídeo original|papel|nome|memória original|economia original (dois números).
    // Fica em arquivo para dar para restaurar mesmo se o Otimizador for encerrado e reaberto pelo vigia.
    const string Prioridades = "prioridades.txt";
    const string Voz = "discord|teamspeak|mumble";

    static string Chave(Process p) { return p.Id + "|" + p.StartTime.Ticks + "|"; }

    // papel: "jogo" sobe; "som" acompanha o jogo, para áudio e voz não falharem; "outro" desce.
    // Devolve false se o Windows não deixar (jogo aberto como administrador ou protegido por anti-cheat).
    public static bool Priorizar(Process p, string papel)
    {
        try
        {
            string chave = Chave(p);
            if (LerLinhas(Prioridades).Any(l => l.StartsWith(chave))) return true;
            int video;
            if (D3DKMTGetProcessSchedulingPriorityClass(p.Handle, out video) != 0) video = 2; // normal
            var cpu = p.PriorityClass;
            // Aberto por um launcher rebaixado, o jogo herda a prioridade baixa; o original dele é a normal.
            if (papel == "jogo" && cpu == ProcessPriorityClass.BelowNormal) { cpu = ProcessPriorityClass.Normal; video = 2; }
            // Alguns programas já se colocam em economia sozinhos (navegadores, por exemplo) e precisam voltar para ela. Windows que não informa: o normal.
            int[] memoria = { 5 }, economia = { 1, 0, 0 };
            if (!GetProcessInformation(p.Handle, 0, memoria, 4)) memoria[0] = 5;
            if (!GetProcessInformation(p.Handle, 4, economia, 12)) economia[1] = economia[2] = 0;
            string linha = chave + cpu + "|" + video + "|" + papel + "|" + p.ProcessName + "|" + memoria[0] + "|" + economia[1] + "|" + economia[2] + Environment.NewLine;

            if (papel == "outro")
            {
                Insistir(() => File.AppendAllText(Dados(Prioridades), linha)); // antes de mudar: sem a linha, ele nunca voltaria ao normal
                if (cpu != ProcessPriorityClass.Idle) p.PriorityClass = ProcessPriorityClass.BelowNormal;
                D3DKMTSetProcessSchedulingPriorityClass(p.Handle, 1); // abaixo do normal
                Economia(p, 1, 1);
                MemoriaPrioridade(p, 2); // baixa: se faltar RAM, o Windows tira destes antes do jogo
                return true;
            }
            // Alta, e não "tempo real", que pode travar mouse, teclado e som.
            p.PriorityClass = ProcessPriorityClass.High;
            Insistir(() => File.AppendAllText(Dados(Prioridades), linha)); // só depois de aceita, para o resumo não mentir
            if (papel == "jogo") MemoriaPrioridade(p, 5);
            if (papel == "jogo" && D3DKMTSetProcessSchedulingPriorityClass(p.Handle, 4) != 0) D3DKMTSetProcessSchedulingPriorityClass(p.Handle, 3);
            return true;
        }
        catch (Exception) { return false; } // sem permissão ou já encerrado
    }

    static void MemoriaPrioridade(Process p, int valor) { SetProcessInformation(p.Handle, 0, ref valor, 4); }

    // Modo de eficiência, o mesmo do Gerenciador de Tarefas: gasta menos processador e deixa a frequência para o jogo. Desligado, o Windows volta a decidir.
    static void Economia(Process p, int controle, int estado) { SetProcessInformation(p.Handle, 4, new[] { 1, controle, estado }, 12); }

    // Antes de abrir o jogo: o que continuou aberto desce; som e voz sobem.
    static void PriorizarAbertos()
    {
        foreach (var p in Processos(null).Where(DoUsuario))
        {
            bool som = Conexao(p.ProcessName) || Regex.IsMatch(p.ProcessName, Voz, RegexOptions.IgnoreCase);
            if (!som && Essencial(p.ProcessName)) continue; // touchpad, controle e antivírus ficam como estão
            Priorizar(p, som ? "som" : "outro");
        }
    }

    static int ultimoJogo; // já priorizado: evita reler o mesmo processo a cada 2 segundos

    // O jogo é o programa em primeiro plano que não estava aberto antes; vale também para o que um launcher abre (Steam, Minecraft), mas não para o launcher.
    // No turbo comum, só o que está em tela cheia.
    public static void PriorizarJogo(bool soTelaCheia = false)
    {
        int id;
        if (GetWindowThreadProcessId(GetForegroundWindow(), out id) == 0 || id == ultimoJogo || soTelaCheia && id != emTela) return;
        try
        {
            using (var p = Process.GetProcessById(id))
            {
                if (DoUsuario(p) && !NaoEJogo(p.ProcessName, JogoAberto) && Priorizar(p, "jogo")) ultimoJogo = id;
            }
        }
        catch (ArgumentException) { } // fechou agora
        catch (InvalidOperationException) { }
    }

    public static string ResumoPrioridade()
    {
        var nomes = LerLinhas(Prioridades).Select(l => l.Split('|')).Where(c => c.Length == 9 && c[4] == "jogo").Select(c => c[5]).Distinct().ToList();
        return nomes.Count > 0 ? "Tiveram prioridade: " + string.Join(", ", nomes) + "."
            : "O jogo não aceitou a prioridade (anti-cheat ou administrador).";
    }

    public static void RestaurarPrioridades()
    {
        ultimoJogo = 0;
        var linhas = LerLinhas(Prioridades).Select(l => l.Split('|')).Where(c => c.Length == 9).ToList();
        if (linhas.Count > 0) SubirFilhos(linhas);
        foreach (var c in linhas)
            try
            {
                var p = Process.GetProcessById(int.Parse(c[0]));
                if (Chave(p) != c[0] + "|" + c[1] + "|") continue; // o número já é de outro programa
                p.PriorityClass = (ProcessPriorityClass)Enum.Parse(typeof(ProcessPriorityClass), c[2]);
                D3DKMTSetProcessSchedulingPriorityClass(p.Handle, int.Parse(c[3]));
                if (c[4] == "outro") Economia(p, int.Parse(c[7]), int.Parse(c[8]));
                MemoriaPrioridade(p, int.Parse(c[6]));
            }
            catch (Exception) { } // já encerrado
        Apagar(Prioridades);
    }

    // O que um programa rebaixado abre já nasce rebaixado, e não está anotado: sem isto, ficaria assim até ser fechado.
    static void SubirFilhos(List<string[]> linhas)
    {
        var anotados = new HashSet<string>(linhas.Select(c => c[0]));
        int id;
        foreach (int filho in ComAuxiliares(linhas.Where(c => c[4] == "outro" && c[2] != "BelowNormal" && int.TryParse(c[0], out id)).Select(c => int.Parse(c[0]))).Where(i => !anotados.Contains(i.ToString())))
            try { using (var p = Process.GetProcessById(filho)) if (p.PriorityClass == ProcessPriorityClass.BelowNormal && DoUsuario(p)) p.PriorityClass = ProcessPriorityClass.Normal; }
            catch (Exception) { } // já encerrado
    }
}

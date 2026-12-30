// Resultado do turbo: mede o PC antes e depois, e o FPS de cada partida com e sem o turbo.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

static partial class Sistema
{
    // ---------- Antes e depois ----------

    const string Resultado = "resultado.txt"; // data, antes, depois e memória da área de trabalho fechada
    static double conta;

    static void Trabalhar(int n) { double a = 1.1; for (int i = 0; i < n; i++) a = Math.Sqrt(a * a + i % 7); conta = a; }

    // Um jogo de mentira, só de processador: a cada quadro, a parte principal espera os ajudantes, como nos jogos de verdade.
    // Devolve o tempo de cada quadro. Não mede a placa de vídeo, que o turbo não muda.
    public static List<float> SimularJogo(double segundos)
    {
        int ajudantes = Math.Max(1, Math.Min(3, Environment.ProcessorCount - 1));
        var tempos = new List<float>();
        bool fim = false;
        using (var encontro = new Barrier(ajudantes + 1))
        {
            var linhas = Enumerable.Range(0, ajudantes).Select(i => new Thread(() =>
            {
                while (true) { encontro.SignalAndWait(); if (fim) return; Trabalhar(250000); encontro.SignalAndWait(); }
            })).ToList();
            linhas.ForEach(t => t.Start());
            Trabalhar(300000); // aquecimento
            var relogio = Stopwatch.StartNew();
            for (double antes = 0; relogio.Elapsed.TotalSeconds < segundos;)
            {
                Trabalhar(300000);
                encontro.SignalAndWait();
                Trabalhar(250000);
                encontro.SignalAndWait();
                double agora = relogio.Elapsed.TotalMilliseconds;
                tempos.Add((float)(agora - antes));
                antes = agora;
            }
            fim = true;
            encontro.SignalAndWait();
            linhas.ForEach(t => t.Join());
        }
        return tempos;
    }

    // Processo à parte: é ele que recebe a prioridade que o jogo teria. FPS e pior 1% voltam no código de saída.
    // Vale a rodada do meio de três: uma travada isolada do Windows mudaria o pior 1% em mais de 20%, sem nada ter mudado no PC.
    public static int ServirSimulacao()
    {
        var rodadas = Enumerable.Range(0, 3).Select(i => { var h = new Histograma(); h.Somar(SimularJogo(1.5)); return h; }).ToList();
        Func<Func<Histograma, double>, int> meio = f => Math.Min(32767, (int)rodadas.Select(f).OrderBy(x => x).ElementAt(1));
        return meio(h => h.Fps) | meio(h => h.Pior) << 16;
    }

    // Quadros por segundo e pior 1% no jogo simulado, processador ocupado (%), RAM livre (MB) e processos abertos.
    public static double[] Medir(bool simular, bool prioridade)
    {
        long o1, k1, u1, o2, k2, u2;
        GetSystemTimes(out o1, out k1, out u1);
        Thread.Sleep(1500);
        GetSystemTimes(out o2, out k2, out u2);
        double total = k2 - k1 + u2 - u1; // o tempo do núcleo já inclui o ocioso
        var m = new MemoryStatusEx();
        GlobalMemoryStatusEx(m);
        int codigo = 0;
        if (simular)
            using (var p = Process.Start(new ProcessStartInfo(Application.ExecutablePath, "--simular") { UseShellExecute = false }))
            {
                if (prioridade) try { p.PriorityClass = ProcessPriorityClass.High; } catch (InvalidOperationException) { }
                if (p.WaitForExit(20000)) codigo = Math.Max(0, p.ExitCode); else p.Kill();
            }
        return new[] { codigo & 0xFFFF, codigo >> 16, total <= 0 ? 0 : Math.Max(0, 100 - 100 * (o2 - o1) / total), m.Livre >> 20, Process.GetProcesses().Length };
    }

    static string Numeros(double[] m) { return string.Join("|", m.Select(x => x.ToString("F1", System.Globalization.CultureInfo.InvariantCulture))); }
    static double[] LerNumeros(string linha) { return linha.Split('|').Select(x => { double n; double.TryParse(x, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out n); return n; }).ToArray(); }

    // Se o turbo já estava ligado, vale o "antes" medido quando ele ligou: medir agora esconderia o que ele já fez.
    public static string ComResultado(bool simular, Func<string> ligar)
    {
        var salvo = LerLinhas(Resultado);
        double[] antes = TurboLigado && salvo.Length >= 3 ? LerNumeros(salvo[1]) : Medir(simular, false);
        string aviso = ligar();
        SalvarLinhas(Resultado, new[] { DateTime.Now.ToString("dd/MM/yyyy HH:mm"), Numeros(antes), Numeros(Medir(simular, true)) });
        return aviso + "\n\n" + ResumoResultado();
    }

    // Uma linha do resultado. Ganho: 1 melhorou, -1 piorou, 0 igual.
    public class Medida { public string Nome, Antes, Depois, Mudanca = ""; public int Ganho; }

    static Medida Comparar(string nome, double antes, double depois, double margem)
    {
        double p = (depois / antes - 1) * 100;
        bool igual = Math.Abs(p) < margem;
        return new Medida { Nome = nome, Antes = antes.ToString("N0"), Depois = depois.ToString("N0"), Mudanca = igual ? "igual" : p.ToString("+0;-0") + "%", Ganho = igual ? 0 : Math.Sign(p) };
    }
    static Medida Mostrar(string nome, double antes, double depois, string formato, string unidade, bool menosMelhor, double margem = 0)
    {
        string a = antes.ToString(formato), d = depois.ToString(formato);
        return new Medida { Nome = nome, Antes = a + unidade, Depois = d + unidade, Ganho = a == d || Math.Abs(depois - antes) < margem ? 0 : depois > antes != menosMelhor ? 1 : -1 };
    }

    // Vazia se ainda não há resultado. "quando" é a data dele.
    public static List<Medida> Medidas(out string quando)
    {
        var linhas = new List<Medida>();
        var l = LerLinhas(Resultado);
        quando = l.FirstOrDefault() ?? "";
        if (l.Length < 3) return linhas;
        double[] a = LerNumeros(l[1]), d = LerNumeros(l[2]);
        if (a.Length < 5 || d.Length < 5) return linhas;
        if (a[0] > 0 && d[0] > 0) linhas.Add(Comparar("Jogo simulado, quadros por segundo", a[0], d[0], 5));
        if (a[1] > 0 && d[1] > 0) linhas.Add(Comparar("Jogo simulado, nas travadas (pior 1%)", a[1], d[1], 15));
        linhas.Add(Mostrar("Processador ocupado por outros programas", a[2], d[2], "N0", "%", true, 5)); // com o PC parado, o uso já varia de 3% a 7% sozinho
        linhas.Add(Mostrar("RAM livre", a[3] / 1024, d[3] / 1024, "N1", " GB", false));
        linhas.Add(Mostrar("Processos abertos", a[4], d[4], "N0", "", true));
        if (l.Length > 3) linhas.Add(new Medida { Nome = "RAM liberada ao fechar a área de trabalho", Antes = "", Depois = l[3] + " MB", Ganho = 1 });
        return linhas;
    }

    public static string ResumoResultado()
    {
        string quando;
        var linhas = Medidas(out quando);
        return linhas.Count == 0 ? "" : "ANTES → DEPOIS (" + quando + ")\n" + string.Join("\n", linhas.Select(m => m.Nome + ": " + (m.Antes == "" ? "" : m.Antes + " → ") + m.Depois
            + (m.Mudanca == "" ? "" : m.Ganho == 0 ? " (igual, dentro da margem do teste)" : " (" + m.Mudanca + ")")));
    }

    // ---------- FPS das partidas ----------

    // Conta os quadros por duração, de 0,1 em 0,1 ms: horas de jogo cabem em 40 KB.
    public class Histograma
    {
        readonly int[] faixas = new int[10000];
        public int Quadros;
        public double Soma;

        public void Somar(IEnumerable<float> tempos)
        {
            foreach (float t in tempos)
            {
                if (t >= 1000) continue; // jogo em segundo plano ou carregando
                faixas[Math.Max(0, (int)(t * 10))]++;
                Quadros++;
                Soma += t;
            }
        }

        public double Fps { get { return Soma > 0 ? Quadros * 1000 / Soma : 0; } }

        // FPS médio dos quadros mais lentos (1%): é o que se sente como travada.
        public double Pior
        {
            get
            {
                int faltam = Math.Max(1, Quadros / 100), n = 0;
                double soma = 0;
                for (int i = faixas.Length - 1; i >= 0 && n < faltam; i--) { int usar = Math.Min(faixas[i], faltam - n); n += usar; soma += usar * (i + 0.5) / 10; }
                return soma > 0 ? n * 1000 / soma : 0;
            }
        }
    }

    const string HistoricoFps = "fps.txt"; // jogo|com ou sem|FPS|pior 1%|segundos
    static Histograma partida;
    static int jogoMedido;
    static string nomeMedido, modoMedido;
    static long ultimoQuadro;
    public static int QuadrosDaPartida { get { return partida == null ? 0 : partida.Quadros; } }

    // Chamado de tempos em tempos. Só conta com o jogo na frente.
    public static void AnotarPartida()
    {
        if (!FpsAtivo) return;
        int id;
        if (GetWindowThreadProcessId(GetForegroundWindow(), out id) == 0 || id == 0 || id != emTela && !(ModoJogo && id == ultimoJogo)) return;
        AnotarPartida(id, Economizando ? "com" : "sem");
    }

    public static void AnotarPartida(int id, string modo)
    {
        if (id != jogoMedido || modo != modoMedido)
        {
            FecharPartida();
            try { using (var p = Process.GetProcessById(id)) nomeMedido = p.ProcessName; } catch (ArgumentException) { return; }
            jogoMedido = id;
            modoMedido = modo;
            partida = new Histograma();
            ultimoQuadro = Stopwatch.GetTimestamp();
        }
        MedirPrograma(id);
        long desde = ultimoQuadro;
        partida.Somar(TemposDeQuadro(id, 30, desde, out ultimoQuadro));
    }

    // Guarda a partida, se durou o bastante, e devolve o resumo dela.
    public static string FecharPartida()
    {
        var h = partida;
        partida = null;
        jogoMedido = 0;
        if (h == null || h.Soma < 60000) return "";
        SalvarLinhas(HistoricoFps, LerLinhas(HistoricoFps).Concat(new[] { nomeMedido + "|" + modoMedido + "|" + Numeros(new[] { h.Fps, h.Pior, h.Soma / 1000 }) }).Reverse().Take(200).Reverse());
        return "Nesta partida: " + h.Fps.ToString("N0") + " FPS em média e " + h.Pior.ToString("N0") + " nas travadas (pior 1%), em " + (h.Soma / 60000).ToString("N0") + " min.";
    }

    // Um jogo por linha, do mais recente para o mais antigo, com a média das partidas pelo tempo jogado.
    public static string ResumoFps()
    {
        var linhas = LerLinhas(HistoricoFps).Select(l => l.Split(new[] { '|' }, 3)).Where(c => c.Length == 3).Reverse()
            .Select(c => new { Jogo = c[0], Com = c[1] == "com", N = LerNumeros(c[2]) }).Where(x => x.N.Length == 3 && x.N[2] > 0).ToList();
        Func<IEnumerable<double[]>, int, double> media = (ns, i) => ns.Sum(n => n[i] * n[2]) / ns.Sum(n => n[2]);
        return string.Join("\n", linhas.GroupBy(x => x.Jogo).Take(5).Select(g =>
        {
            var com = g.Where(x => x.Com).Select(x => x.N).ToList();
            var sem = g.Where(x => !x.Com).Select(x => x.N).ToList();
            Func<string, List<double[]>, string> parte = (t, ns) => t + " " + media(ns, 0).ToString("N0") + " FPS (pior 1%: " + media(ns, 1).ToString("N0") + ")";
            if (com.Count == 0 || sem.Count == 0) return g.Key + ": " + (com.Count > 0 ? parte("com turbo", com) : parte("sem turbo", sem));
            double ganho = (media(com, 0) / media(sem, 0) - 1) * 100;
            return g.Key + ": " + parte("sem turbo", sem) + " → " + parte("com turbo", com) + ", " + ganho.ToString("+0;-0;0") + "%";
        }));
    }

    public static string TextoFps()
    {
        string fps = ResumoFps();
        return ((fps == "" ? "No modo jogo, o FPS é medido sozinho, em partidas de mais de 1 minuto." : fps)
            + "\n\nPara comparar, marque FPS em \"Monitoramento\" e jogue uma vez em tela cheia sem o turbo.").Replace("\n", "\r\n");
    }
}

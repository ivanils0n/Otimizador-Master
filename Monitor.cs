// Monitoramento: sensores, contagem de FPS, aba com gráfico e painel por cima do jogo.
// Nada é injetado no jogo: o FPS vem dos eventos de vídeo do próprio Windows, lidos por um segundo processo; em algumas contas ele precisa ser administrador.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO.MemoryMappedFiles;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

class Sensor
{
    public string Id, Nome, Curto, Unidade, Formato = "N0", Nota = "";
    public float Escala = 100; // altura mínima do gráfico: larga, para variação pequena não parecer um salto
    public Func<string> Peca; // nome da peça, que entra no lugar do nome curto
    public float Minimo = float.NaN, Maximo = float.NaN;
    public readonly List<float> Historico = new List<float>(); // NaN = sem leitura naquele segundo
    public float Agora = float.NaN; // o FPS muda aqui duas vezes por segundo; o histórico, uma

    public void Anotar(float valor)
    {
        Agora = valor;
        Historico.Add(valor);
        if (Historico.Count > 300) Historico.RemoveAt(0);
        if (float.IsNaN(valor)) return;
        if (!(Minimo <= valor)) Minimo = valor; // a comparação com NaN dá falso, então a primeira leitura sempre entra
        if (!(Maximo >= valor)) Maximo = valor;
    }
    public void Zerar() { Agora = Minimo = Maximo = float.NaN; Historico.Clear(); }
    public string Rotulo { get { string nome = Peca == null ? null : Peca(); return string.IsNullOrEmpty(nome) ? Curto : nome; } }
    public string Escrever(float v) { return float.IsNaN(v) ? "—" : (v.ToString(Formato) + " " + Unidade).Trim(); }
}

static partial class Sistema
{
    public static List<Sensor> Sensores()
    {
        return new List<Sensor> {
            new Sensor { Id = "fps", Nome = "FPS", Curto = "FPS", Escala = 240, Nota = "Do programa em uso" },
            new Sensor { Id = "low", Nome = "1% low", Curto = "1% low", Unidade = "FPS", Escala = 240, Nota = "Os piores momentos dos últimos 30 s" },
            new Sensor { Id = "quadro", Nome = "Tempo de quadro", Curto = "Quadro", Unidade = "ms", Formato = "N1", Escala = 50, Nota = "Menor e constante é melhor" },
            new Sensor { Id = "grafico", Nome = "Gráfico do tempo de quadro", Curto = "", Nota = "Só aparece no jogo" },
            new Sensor { Id = "gpu", Nome = "Placa de vídeo: uso", Curto = "GPU", Peca = () => nomeGpu, Unidade = "%" },
            new Sensor { Id = "gputemp", Nome = "Placa de vídeo: temperatura", Curto = "GPU temp.", Unidade = "°C" },
            new Sensor { Id = "gpuponto", Nome = "Placa de vídeo: ponto mais quente", Curto = "GPU máx.", Unidade = "°C" },
            new Sensor { Id = "vramtemp", Nome = "Memória de vídeo: temperatura", Curto = "VRAM temp.", Unidade = "°C" },
            new Sensor { Id = "gpuclock", Nome = "Placa de vídeo: frequência", Curto = "GPU clock", Unidade = "MHz", Escala = 4000 },
            new Sensor { Id = "gpuwatt", Nome = "Placa de vídeo: consumo", Curto = "GPU cons.", Unidade = "W", Escala = 400, Nota = "Placas antigas: só o chip" },
            new Sensor { Id = "gpuvent", Nome = "Placa de vídeo: ventoinha", Curto = "GPU vent.", Unidade = "RPM", Escala = 4000, Nota = "0 = placa fria" },
            new Sensor { Id = "vram", Nome = "Memória de vídeo em uso", Curto = "VRAM", Unidade = "GB", Escala = 16, Formato = "N1" },
            new Sensor { Id = "cpu", Nome = "Processador: uso", Curto = "CPU", Peca = () => nomeCpu, Unidade = "%" },
            new Sensor { Id = "cputemp", Nome = "Processador: temperatura", Curto = "CPU temp.", Unidade = "°C", Nota = "Ao marcar, pede administrador" },
            new Sensor { Id = "cpuclock", Nome = "Processador: frequência", Curto = "CPU clock", Unidade = "MHz", Escala = 6000 },
            new Sensor { Id = "ram", Nome = "Memória RAM em uso", Curto = "RAM", Unidade = "GB", Escala = 32, Formato = "N1" },
        };
    }

    static string nomeCpu, nomeGpu; // vazio = não reconhecido, e aparece CPU ou GPU
    static int marca, modelo; // códigos PCI da placa de vídeo principal; 0 = não reconhecida
    static readonly object umaLeitura = new object();
    static readonly string[] DaPlaca = { "gputemp", "gpuponto", "vramtemp", "gpuclock", "gpuwatt", "gpuvent", "vram" };
    static List<string> faltam;

    // O que este PC não informa: descoberto uma vez, na primeira leitura, e fica fora da lista e do painel.
    public static List<string> Faltam()
    {
        lock (umaLeitura)
        {
            if (faltam != null) return faltam;
            var lidos = LerSensores(DaPlaca.ToList());
            return faltam = DaPlaca.Where(id => !lidos.ContainsKey(id)).Concat(ModuloCpu == null ? new[] { "cputemp" } : new string[0]).ToList();
        }
    }

    // Só o modelo, para caber no painel: "12th Gen Intel(R) Core(TM) i5-12400F" vira "i5-12400F".
    public static string NomeCurto(string inteiro)
    {
        if (inteiro.Contains("Microsoft")) return ""; // vídeo básico do Windows, sem o driver da placa
        string nome = Regex.Replace(inteiro, @"\((R|TM|C)\)|™|®|@.*|\bwith .*|\d+th Gen|\b(Intel|AMD|NVIDIA|GeForce|Radeon|Core|CPU|Processor|Graphics|(\d+|Six|Eight|Twelve|Sixteen)-Core)\b", " ", RegexOptions.IgnoreCase);
        string curto = Regex.Replace(nome, @"\s+", " ").Trim();
        return curto == "" ? inteiro : curto; // "AMD Radeon Graphics" ficaria vazio
    }

    // ---------- Sensores do Windows e do driver ----------

    [DllImport("kernel32.dll")]
    static extern bool GetSystemTimes(out long ocioso, out long nucleo, out long usuario);

    delegate IntPtr Reservar(int bytes);
    static readonly Reservar reservar = Marshal.AllocCoTaskMem; // guardado num campo: o driver usa depois
    [DllImport("atiadlxx.dll")]
    static extern int ADL2_Main_Control_Create(Reservar memoria, int soConectadas, out IntPtr contexto);
    [DllImport("atiadlxx.dll")]
    static extern int ADL2_Adapter_NumberOfAdapters_Get(IntPtr contexto, out int total);
    [DllImport("atiadlxx.dll")]
    static extern int ADL2_New_QueryPMLogData_Get(IntPtr contexto, int placa, int[] dados);
    [DllImport("atiadlxx.dll")]
    static extern int ADL2_Overdrive5_CurrentActivity_Get(IntPtr contexto, int placa, int[] dados);
    [DllImport("atiadlxx.dll")]
    static extern int ADL2_Overdrive5_Temperature_Get(IntPtr contexto, int placa, int sensor, int[] dados);
    [DllImport("atiadlxx.dll")]
    static extern int ADL2_Overdrive5_FanSpeed_Get(IntPtr contexto, int placa, int sensor, int[] dados);
    [DllImport("atiadlxx.dll")]
    static extern int ADL2_Overdrive6_CurrentPower_Get(IntPtr contexto, int placa, int tipo, out int valor);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr LoadLibraryW(string arquivo);
    [DllImport("nvml.dll")]
    static extern int nvmlInit_v2();
    [DllImport("nvml.dll")]
    static extern int nvmlDeviceGetHandleByIndex_v2(uint placa, out IntPtr aberta);
    [DllImport("nvml.dll")]
    static extern int nvmlDeviceGetClockInfo(IntPtr placa, int tipo, out uint mhz);
    [DllImport("nvml.dll")]
    static extern int nvmlDeviceGetPowerUsage(IntPtr placa, out uint miliwatts);
    [DllImport("nvml.dll")]
    static extern int nvmlDeviceGetTemperature(IntPtr placa, int sensor, out uint graus);

    [StructLayout(LayoutKind.Sequential, Pack = 4)] // 20 bytes: sem o Pack, a segunda placa seria lida no lugar errado
    struct PlacaKmt { public uint Id; public long Luid; public uint Saidas; public int Preciso; }
    [StructLayout(LayoutKind.Sequential)]
    struct ListaKmt { public uint Total; public IntPtr Placas; }
    [StructLayout(LayoutKind.Sequential)]
    struct ConsultaKmt { public uint Placa; public int Tipo; public IntPtr Dados; public int Bytes; }
    [DllImport("gdi32.dll")]
    static extern int D3DKMTEnumAdapters2(ref ListaKmt lista);
    [DllImport("gdi32.dll")]
    static extern int D3DKMTQueryAdapterInfo(ref ConsultaKmt consulta);
    [DllImport("gdi32.dll")]
    static extern int D3DKMTCloseAdapter(ref uint placa);

    static long ociosoAntes, totalAntes;
    static float megahertz;
    static PerformanceCounter desempenho;
    static List<PerformanceCounter> vram;
    static IntPtr adl;
    static int placaAdl = -2; // -2 = ainda não procurou; -1 = não é AMD
    static bool adlAntiga; // anterior à RX 5000: responde por outras funções
    static IntPtr placaNvidia;
    static bool procurouNvidia;
    static string luid = ""; // como o Windows chama a placa principal nos contadores de uso
    static Dictionary<string, CounterSample> motores = new Dictionary<string, CounterSample>();

    // Uma leitura de tudo, menos FPS. Sensor que este PC não tem fica de fora, sem derrubar os outros.
    // Chamado de um segmento por vez: guarda a leitura anterior para calcular o uso.
    // "so": lê apenas esses, para não gastar com o que ninguém está vendo.
    public static Dictionary<string, float> LerSensores(List<string> so = null) { lock (umaLeitura) return LerTudo(so); }

    static Dictionary<string, float> LerTudo(List<string> so)
    {
        Func<string, bool> quer = id => so == null || so.Contains(id);
        var r = new Dictionary<string, float>();
        Action<Action> tentar = a => { try { a(); } catch (Exception) { } };
        if (quer("cpu")) tentar(() =>
        {
            long ocioso, nucleo, usuario;
            GetSystemTimes(out ocioso, out nucleo, out usuario);
            long total = nucleo + usuario; // o tempo do núcleo já inclui o ocioso
            if (totalAntes != 0 && total > totalAntes) r["cpu"] = 100f * (1 - (ocioso - ociosoAntes) / (float)(total - totalAntes));
            ociosoAntes = ocioso;
            totalAntes = total;
        });
        if (quer("cpuclock")) tentar(() =>
        {
            if (desempenho == null)
            {
                megahertz = Numero(Wmi("SELECT MaxClockSpeed FROM Win32_Processor")[0], "MaxClockSpeed");
                desempenho = new PerformanceCounter("Processor Information", "% Processor Performance", "_Total", true);
                desempenho.NextValue(); // a primeira leitura é sempre zero
                return;
            }
            r["cpuclock"] = megahertz * desempenho.NextValue() / 100;
        });
        if (quer("ram")) tentar(() =>
        {
            var m = new MemoryStatusEx();
            GlobalMemoryStatusEx(m);
            r["ram"] = (m.Total - m.Livre) / 1073741824f;
        });
        if (quer("vram")) tentar(() =>
        {
            if (vram == null) vram = new PerformanceCounterCategory("GPU Adapter Memory").GetInstanceNames().Select(n => new PerformanceCounter("GPU Adapter Memory", "Dedicated Usage", n, true)).ToList();
            if (vram.Count > 0) r["vram"] = vram.Max(c => c.NextValue()) / 1073741824f;
        });
        tentar(() => { float t = TemperaturaCpu(); if (!float.IsNaN(t)) r["cputemp"] = t; });
        if (quer("cpu")) tentar(() => { if (nomeCpu != null) return; nomeCpu = ""; nomeCpu = NomeCurto(Texto(Wmi("SELECT Name FROM Win32_Processor")[0], "Name")); });
        if (so == null || so.Any(id => id.StartsWith("gpu") || id == "vramtemp"))
        {
            tentar(AcharPlaca);
            if (marca == 0 || marca == 0x1002) tentar(() => LerAmd(r));
            if (marca == 0x10DE) tentar(() => LerNvidia(r));
        }
        if (new[] { "gputemp", "gpuvent", "gpuclock" }.Any(id => quer(id) && !r.ContainsKey(id) && (faltam == null || !faltam.Contains(id)))) tentar(() => LerPlacaWindows(r));
        if (quer("gpu") && !r.ContainsKey("gpu")) tentar(() => LerUsoWindows(r));
        return r;
    }

    // Uma vez só; com vídeo integrado e placa, vale a de mais memória.
    static void AcharPlaca()
    {
        if (nomeGpu != null) return;
        nomeGpu = "";
        var v = Wmi("SELECT Name, AdapterRAM, PNPDeviceID FROM Win32_VideoController").Where(x => Texto(x, "PNPDeviceID").StartsWith("PCI")).OrderByDescending(x => Numero(x, "AdapterRAM")).First();
        nomeGpu = NomeCurto(Texto(v, "Name"));
        var pci = Regex.Match(Texto(v, "PNPDeviceID"), @"VEN_(\w{4})&DEV_(\w{4})");
        if (!pci.Success) return;
        marca = Convert.ToInt32(pci.Groups[1].Value, 16);
        modelo = Convert.ToInt32(pci.Groups[2].Value, 16);
    }

    static void LerAmd(Dictionary<string, float> r)
    {
        var d = new int[2048]; // tamanho e depois 256 pares "existe, valor"
        var a = new int[10]; // ADLPMActivity: 1 = frequência em 10 kHz. O uso (4) pula entre 0 e 100; vale o do Windows
        a[0] = 40;
        if (placaAdl == -2)
        {
            placaAdl = -1; // sem o driver da AMD, a chamada abaixo lança e não tenta de novo
            int total;
            if (ADL2_Main_Control_Create(reservar, 1, out adl) != 0 || ADL2_Adapter_NumberOfAdapters_Get(adl, out total) != 0) return;
            // shortcut: usa a primeira placa AMD que responde; escolher a placa só se alguém tiver duas.
            for (int i = 0; i < total && placaAdl < 0; i++) if (ADL2_New_QueryPMLogData_Get(adl, i, d) == 0 && d[1 + 8 * 2] != 0) placaAdl = i;
            for (int i = 0; i < total && placaAdl < 0; i++) if (ADL2_Overdrive5_CurrentActivity_Get(adl, i, a) == 0 && a[1] > 0) { placaAdl = i; adlAntiga = true; }
        }
        if (placaAdl < 0) return;
        if (adlAntiga)
        {
            if (ADL2_Overdrive5_CurrentActivity_Get(adl, placaAdl, a) == 0) r["gpuclock"] = a[1] / 100f;
            int watts;
            if (ADL2_Overdrive6_CurrentPower_Get(adl, placaAdl, 0, out watts) == 0 && watts > 0) r["gpuwatt"] = watts / 256f;
            var t = new[] { 8, 0 };
            if (ADL2_Overdrive5_Temperature_Get(adl, placaAdl, 0, t) == 0 && t[1] > 0) r["gputemp"] = t[1] / 1000f;
            var v = new[] { 16, 2, 0, 0 }; // 2 = em RPM
            if (ADL2_Overdrive5_FanSpeed_Get(adl, placaAdl, 0, v) == 0 && v[1] == 2) r["gpuvent"] = v[2];
            return;
        }
        if (ADL2_New_QueryPMLogData_Get(adl, placaAdl, d) != 0) return;
        Action<string, int> por = (id, sensor) => { if (!r.ContainsKey(id) && d[1 + sensor * 2] != 0) r[id] = d[2 + sensor * 2]; };
        por("gpuclock", 1);
        por("gputemp", 8);
        por("vramtemp", 9);
        por("gpuvent", 14);
        por("gpu", 19);
        por("gpuponto", 27);
        por("gpuwatt", 73); // placa inteira; as mais antigas só informam o chip (23)
        por("gpuwatt", 23);
    }

    // NVML: vem com o driver da NVIDIA e não pede administrador.
    static void LerNvidia(Dictionary<string, float> r)
    {
        if (!procurouNvidia)
        {
            procurouNvidia = true; // sem a biblioteca, a chamada abaixo lança e não tenta de novo
            string pasta = Environment.GetFolderPath(Environment.SpecialFolder.System) + @"\nvml.dll"; // drivers antigos guardam em outro lugar
            LoadLibraryW(System.IO.File.Exists(pasta) ? pasta : Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) + @"\NVIDIA Corporation\NVSMI\nvml.dll");
            // shortcut: usa a primeira placa NVIDIA; escolher a placa só se alguém tiver duas.
            if (nvmlInit_v2() != 0 || nvmlDeviceGetHandleByIndex_v2(0, out placaNvidia) != 0) placaNvidia = IntPtr.Zero;
        }
        if (placaNvidia == IntPtr.Zero) return;
        uint v;
        if (nvmlDeviceGetClockInfo(placaNvidia, 0, out v) == 0) r["gpuclock"] = v;
        if (nvmlDeviceGetPowerUsage(placaNvidia, out v) == 0) r["gpuwatt"] = v / 1000f;
        if (nvmlDeviceGetTemperature(placaNvidia, 0, out v) == 0) r["gputemp"] = v;
    }

    static bool PerguntarKmt(uint placa, int tipo, IntPtr dados, int bytes)
    {
        Marshal.Copy(new byte[64], 0, dados, 64);
        var c = new ConsultaKmt { Placa = placa, Tipo = tipo, Dados = dados, Bytes = bytes };
        return D3DKMTQueryAdapterInfo(ref c) == 0;
    }

    // O mesmo dado que o Gerenciador de Tarefas mostra, para qualquer marca. Só completa o que o driver não disse.
    static void LerPlacaWindows(Dictionary<string, float> r)
    {
        var lista = new ListaKmt();
        if (D3DKMTEnumAdapters2(ref lista) != 0 || lista.Total == 0) return;
        int bytes = Marshal.SizeOf(typeof(PlacaKmt));
        lista.Placas = Marshal.AllocHGlobal(bytes * (int)lista.Total);
        IntPtr dados = Marshal.AllocHGlobal(64);
        Action<string, float> por = (id, valor) => { if (!r.ContainsKey(id)) r[id] = valor; };
        try
        {
            if (D3DKMTEnumAdapters2(ref lista) != 0) return;
            bool achou = false;
            for (int i = 0; i < lista.Total; i++)
            {
                var placa = (PlacaKmt)Marshal.PtrToStructure(new IntPtr(lista.Placas.ToInt64() + i * bytes), typeof(PlacaKmt));
                // 31 = códigos PCI: em notebook com duas placas, só interessa a principal.
                if (!achou && PerguntarKmt(placa.Id, 31, dados, 28) && (marca == 0 || Marshal.ReadInt32(dados, 4) == marca && Marshal.ReadInt32(dados, 8) == modelo))
                {
                    achou = true;
                    luid = "luid_0x" + (placa.Luid >> 32).ToString("X8") + "_0x" + ((uint)placa.Luid).ToString("X8");
                    bool ventoinha = PerguntarKmt(placa.Id, 63, dados, 40) && Marshal.ReadInt32(dados, 24) > 0; // vídeo integrado não tem, e 0 RPM enganaria
                    if (PerguntarKmt(placa.Id, 62, dados, 64))
                    {
                        if (Marshal.ReadInt32(dados, 56) > 0) por("gputemp", Marshal.ReadInt32(dados, 56) / 10f);
                        if (ventoinha || Marshal.ReadInt32(dados, 48) > 0) por("gpuvent", Marshal.ReadInt32(dados, 48));
                    }
                    // Em hertz; o driver da AMD usa outra unidade, mas ela já foi lida acima.
                    if (PerguntarKmt(placa.Id, 61, dados, 56) && Marshal.ReadInt64(dados, 8) > 10000000) por("gpuclock", Marshal.ReadInt64(dados, 8) / 1000000f);
                }
                D3DKMTCloseAdapter(ref placa.Id);
            }
        }
        finally { Marshal.FreeHGlobal(lista.Placas); Marshal.FreeHGlobal(dados); }
    }

    static void LerUsoWindows(Dictionary<string, float> r)
    {
        var lido = new PerformanceCounterCategory("GPU Engine").ReadCategory()["Utilization Percentage"];
        var agora = lido.Keys.Cast<string>().Where(n => n.EndsWith("engtype_3D", StringComparison.OrdinalIgnoreCase) && n.IndexOf(luid, StringComparison.OrdinalIgnoreCase) >= 0).ToDictionary(n => n, n => lido[n].Sample);
        if (motores.Count > 0) r["gpu"] = Math.Min(100, agora.Where(a => motores.ContainsKey(a.Key)).Sum(a => CounterSample.Calculate(motores[a.Key], a.Value)));
        motores = agora;
    }

    // ---------- FPS ----------
    // A janela cria a memória compartilhada e diz qual programa medir; o segundo processo (medidor) escreve nela o instante de cada quadro.

    static string NomeFps { get { return EsteNome + "Fps"; } } // os testes têm outro nome e não derrubam o medidor do programa aberto
    const int Alvo = 8, Medido = 16, Contagem = 24, Batida = 56, Inicio = 64, MaxQuadros = 32768; // posições na memória; 32768 quadros = 30 s a 1000 FPS
    static MemoryMappedFile memoriaFps;
    static MemoryMappedViewAccessor quadros;
    static Process medidor;

    // O medidor pode ter sido aberto pela guarda dos serviços: vale o sinal que ele dá a cada segundo.
    public static bool FpsAtivo { get { PrepararFps(); return Stopwatch.GetTimestamp() - quadros.ReadInt64(Batida) < 3 * Stopwatch.Frequency && quadros.ReadInt64(Batida) != 0 && quadros.ReadInt32(PararMedidor) == 0; } }
    public static bool FpsParado { get { return quadros.ReadInt32(PararMedidor) != 0; } }
    public static void PararFps() { PrepararFps(); quadros.Write(PararMedidor, 1); }

    public static void PrepararFps()
    {
        if (quadros != null) return;
        memoriaFps = MemoryMappedFile.CreateOrOpen("Local\\" + NomeFps, Inicio + MaxQuadros * 8);
        quadros = memoriaFps.CreateViewAccessor();
    }

    static Process AbrirMedidor(string verbo = null)
    {
        PrepararFps();
        quadros.Write(PararMedidor, 0);
        return Process.Start(new ProcessStartInfo(Application.ExecutablePath, "--fps " + Process.GetCurrentProcess().Id) { UseShellExecute = verbo != null, Verb = verbo ?? "" });
    }

    // Tenta sem administrador: basta a conta estar no grupo "Usuários de log de desempenho". O medidor fecha junto com o Otimizador.
    public static void AtivarFps(bool pedirAdmin)
    {
        if (FpsAtivo) return;
        PrepararFps();
        if (medidor != null) medidor.WaitForExit(5000); // acabou de ser desligado: espera sair antes de abrir outro
        medidor = AbrirMedidor();
        if (!medidor.WaitForExit(1500)) return;
        if (!pedirAdmin) return;
        if (medidor.ExitCode == 5) medidor = AbrirMedidor("runas"); // 5 = acesso negado
        if (medidor.WaitForExit(1500)) throw new Exception("o Windows não deixou contar os quadros (código " + medidor.ExitCode + ").");
    }

    public static void MedirPrograma(int id) { PrepararFps(); quadros.Write(Alvo, (long)id); }

    // Tempo de cada quadro em ms, do mais antigo para o mais novo, dos últimos segundos pedidos. Vazio se o programa parou de desenhar.
    public static List<float> TemposDeQuadro(int id, int segundos = 30) { long ultimo; return TemposDeQuadro(id, segundos, 0, out ultimo); }

    // "desde": só os quadros depois desse instante; "ultimo" devolve o do mais novo, para continuar dali.
    static List<float> TemposDeQuadro(int id, int segundos, long desde, out long ultimo)
    {
        var tempos = new List<float>();
        ultimo = desde;
        if (quadros == null || quadros.ReadInt64(Medido) != id) return tempos;
        long total = quadros.ReadInt64(Contagem), agora = Stopwatch.GetTimestamp(), seguinte = 0;
        for (long i = total - 1; i >= 0 && i > total - MaxQuadros; i--)
        {
            long t = quadros.ReadInt64(Inicio + i % MaxQuadros * 8);
            if (agora - t > segundos * Stopwatch.Frequency || seguinte != 0 && t > seguinte) break;
            if (seguinte == 0 && agora - t > Stopwatch.Frequency) break;
            if (seguinte == 0) ultimo = Math.Max(desde, t); else tempos.Add((seguinte - t) * 1000f / Stopwatch.Frequency);
            if (t <= desde) break;
            seguinte = t;
        }
        tempos.Reverse();
        return tempos;
    }

    public static void CalcularFps(List<float> tempos, Dictionary<string, float> r)
    {
        if (tempos.Count == 0) return;
        float soma = 0;
        int n = 0;
        while (n < tempos.Count && soma < 1000) soma += tempos[tempos.Count - 1 - n++]; // só o último segundo
        if (soma <= 0) return;
        r["fps"] = n * 1000f / soma;
        r["quadro"] = soma / n;
        if (tempos.Count >= 100) r["low"] = 1000f / tempos.OrderByDescending(t => t).Take(tempos.Count / 100).Average();
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    static extern int StartTraceW(out ulong sessao, string nome, byte[] opcoes);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    static extern int ControlTraceW(ulong sessao, string nome, byte[] opcoes, int acao);
    [DllImport("advapi32.dll")]
    static extern int EnableTraceEx2(ulong sessao, ref Guid fonte, int acao, byte nivel, ulong chaves, ulong todas, int espera, ref Filtros filtros);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    static extern ulong OpenTraceW(IntPtr registro);
    [DllImport("advapi32.dll")]
    static extern int ProcessTrace(ulong[] sessoes, int total, IntPtr inicio, IntPtr fim);
    delegate void AoEvento(IntPtr evento);

    [StructLayout(LayoutKind.Sequential)]
    struct Filtros { public int Versao, Propriedade, Controle; public Guid Origem; public IntPtr Lista; public int Total; }
    [StructLayout(LayoutKind.Sequential)]
    struct Filtro { public long Dados; public int Bytes, Tipo; }

    static byte[] OpcoesDaSessao()
    {
        var o = new byte[120 + 2 * 256]; // EVENT_TRACE_PROPERTIES de 64 bits e espaço para os nomes
        Action<int, int> por = (posicao, valor) => BitConverter.GetBytes(valor).CopyTo(o, posicao);
        por(0, o.Length);
        por(40, 1);       // relógio: QueryPerformanceCounter, o mesmo do Stopwatch
        por(44, 0x20000); // WNODE_FLAG_TRACED_GUID
        por(48, 64);      // KB por bloco
        por(64, 0x110);   // tempo real, sem arquivo, com a linha abaixo em milésimos
        por(68, 50);      // entrega 20 vezes por segundo; em segundos inteiros, o gráfico andaria aos saltos
        por(116, 120);    // onde fica o nome
        return o;
    }

    static int LigarFonte(ulong sessao, string fonte, ulong chaves, params short[] eventos)
    {
        // Só os eventos de quadro pronto; sem o filtro, o Windows mandaria milhares de outros por segundo.
        var ids = new byte[4 + eventos.Length * 2];
        ids[0] = 1;
        ids[2] = (byte)eventos.Length;
        Buffer.BlockCopy(eventos, 0, ids, 4, eventos.Length * 2);
        var preso = GCHandle.Alloc(ids, GCHandleType.Pinned);
        var filtro = GCHandle.Alloc(new Filtro { Dados = preso.AddrOfPinnedObject().ToInt64(), Bytes = ids.Length, Tipo = unchecked((int)0x80000200) }, GCHandleType.Pinned);
        try
        {
            var f = new Filtros { Versao = 2, Lista = filtro.AddrOfPinnedObject(), Total = 1 };
            var guid = new Guid(fonte);
            return EnableTraceEx2(sessao, ref guid, 1, 4, chaves, 0, 0, ref f);
        }
        finally { filtro.Free(); preso.Free(); }
    }

    // Entrega cada evento de uma sessão ao vivo (ou de um arquivo .etl, usado para conferir). Só volta quando a sessão acaba.
    public static int LerEventos(string nome, bool arquivo, Action<IntPtr> aoEvento)
    {
        AoEvento chamada = e => aoEvento(e);
        IntPtr texto = Marshal.StringToHGlobalUni(nome), registro = Marshal.AllocHGlobal(448); // EVENT_TRACE_LOGFILEW de 64 bits
        try
        {
            Marshal.Copy(new byte[448], 0, registro, 448);
            Marshal.WriteIntPtr(registro, arquivo ? 0 : 8, texto);
            Marshal.WriteInt32(registro, 28, 0x10001000 | (arquivo ? 0 : 0x100)); // EVENT_RECORD e horário bruto
            Marshal.WriteIntPtr(registro, 424, Marshal.GetFunctionPointerForDelegate(chamada));
            ulong sessao = OpenTraceW(registro);
            if (sessao == ulong.MaxValue) return Marshal.GetLastWin32Error() == 0 ? -1 : Marshal.GetLastWin32Error();
            return ProcessTrace(new[] { sessao }, 1, IntPtr.Zero, IntPtr.Zero);
        }
        finally { GC.KeepAlive(chamada); Marshal.FreeHGlobal(texto); Marshal.FreeHGlobal(registro); }
    }

    // Um quadro novo do programa medido. "nucleo": evento geral do Windows, usado só se o jogo não emite os do DirectX (Vulkan e OpenGL).
    static long ultimoDirectX;
    public static void AnotarQuadro(int id, long instante, bool nucleo)
    {
        long alvo = quadros.ReadInt64(Alvo);
        if (id != alvo) return;
        if (quadros.ReadInt64(Medido) != alvo) { ultimoDirectX = 0; quadros.Write(Contagem, 0L); quadros.Write(Medido, alvo); }
        if (!nucleo) ultimoDirectX = instante;
        else if (ultimoDirectX != 0 && instante - ultimoDirectX < Stopwatch.Frequency) return;
        long n = quadros.ReadInt64(Contagem);
        quadros.Write(Inicio + n % MaxQuadros * 8, instante);
        quadros.Write(Contagem, n + 1);
    }

    // O medidor: roda até o Otimizador fechar.
    public static int ServirFps(int janela)
    {
        if (IntPtr.Size != 8) return 50; // as posições acima são de 64 bits
        Process dono;
        try { dono = Process.GetProcessById(janela); } catch (ArgumentException) { return 0; }
        PrepararFps();
        ControlTraceW(0, NomeFps, OpcoesDaSessao(), 1); // sobra de uma vez que terminou à força
        ulong sessao;
        int erro = StartTraceW(out sessao, NomeFps, OpcoesDaSessao());
        if (erro != 0) return erro;
        try
        {
            // Com o jogo usando todo o processador, o medidor não pode ficar para trás; ele quase não gasta.
            using (var eu = Process.GetCurrentProcess()) eu.PriorityClass = ProcessPriorityClass.AboveNormal;
            var kernel = new Guid("802ec45a-1e99-4b83-9920-87c98277ba9d");
            int direct = LigarFonte(sessao, "ca11c036-0102-4a2d-a6ad-f03cfed5d3c9", ulong.MaxValue, 42, 55);
            LigarFonte(sessao, "783aca0a-790e-4d7f-8451-aa850511c6b9", ulong.MaxValue, 1);
            LigarFonte(sessao, kernel.ToString(), 0x8000000, 184);
            if (direct != 0) return direct;
            new Thread(() =>
            {
                do quadros.Write(Batida, Stopwatch.GetTimestamp()); while (!dono.WaitForExit(1000) && quadros.ReadInt32(PararMedidor) == 0);
                quadros.Write(Batida, 0L);
                ControlTraceW(0, NomeFps, OpcoesDaSessao(), 1);
            }) { IsBackground = true }.Start();
            Enxugar();
            var bytes = new byte[16];
            var guidKernel = kernel.ToByteArray();
            return LerEventos(NomeFps, false, e =>
            {
                Marshal.Copy(new IntPtr(e.ToInt64() + 24), bytes, 0, 16);
                bool nucleo = bytes.SequenceEqual(guidKernel);
                // DXGI_PRESENT_TEST: o jogo só perguntou se a janela está visível, não desenhou.
                short evento = Marshal.ReadInt16(e, 40);
                if ((evento == 42 || evento == 55) && Marshal.ReadInt16(e, 86) >= 12 && (Marshal.ReadInt32(Marshal.ReadIntPtr(e, 96), 8) & 1) != 0) return;
                AnotarQuadro(Marshal.ReadInt32(e, 12), Marshal.ReadInt64(e, 16), nucleo);
            });
        }
        finally { ControlTraceW(0, NomeFps, OpcoesDaSessao(), 1); }
    }
}

// Painel por cima do jogo: não recebe cliques nem tira o foco dele.
class Painel : Form
{
    [DllImport("user32.dll")]
    static extern bool SetWindowPos(IntPtr janela, IntPtr depois, int x, int y, int largura, int altura, int opcoes);
    [DllImport("user32.dll")]
    static extern bool RegisterHotKey(IntPtr janela, int id, int modificadores, int tecla);
    [DllImport("user32.dll")]
    static extern bool UnregisterHotKey(IntPtr janela, int id);

    public List<Sensor> Linhas = new List<Sensor>();
    public List<float> Quadros = new List<float>();
    public int Canto; // 0 a 3: esquerda/direita em cima, esquerda/direita embaixo
    public Action AoAtalho;
    public readonly Form Dona = new Form { ShowInTaskbar = false }; // Owner fica nulo se ela for fechada antes
    bool atalho;

    public Painel()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.Black;
        ForeColor = Color.White;
        Opacity = 0.8;
        DoubleBuffered = true;
        AccessibleName = "Monitoramento no jogo";
        // Com uma janela dona invisível, o Windows não confunde o painel com a janela principal do programa.
        Owner = Dona;
        // Um pedido para fechar vindo de outro programa chega a todas as janelas; estas duas só somem junto com a principal. Desligar o PC não é impedido.
        FormClosingEventHandler ficar = (s, e) => e.Cancel = e.CloseReason != CloseReason.WindowsShutDown;
        Dona.FormClosing += ficar;
        FormClosing += ficar;
    }

    protected override bool ShowWithoutActivation { get { return true; } }
    protected override CreateParams CreateParams
    {
        // Transparente a cliques, sem ativar, fora do Alt+Tab e sempre por cima.
        get { var p = base.CreateParams; p.ExStyle |= 0x20 | 0x80000 | 0x8000000 | 0x80 | 0x8; return p; }
    }

    // false se outro programa já usa essa tecla.
    public bool Atalho(Keys tecla)
    {
        if (atalho) UnregisterHotKey(Handle, 1);
        int mod = ((tecla & Keys.Control) != 0 ? 2 : 0) | ((tecla & Keys.Shift) != 0 ? 4 : 0) | 0x4000; // 0x4000: segurar a tecla não repete
        return atalho = RegisterHotKey(Handle, 1, mod, (int)(tecla & Keys.KeyCode));
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x312 && AoAtalho != null) AoAtalho();
        base.WndProc(ref m);
    }

    public void Mostrar(Rectangle tela)
    {
        bool grafico = Linhas.Any(l => l.Id == "grafico");
        int textos = Linhas.Count(l => l.Id != "grafico"), linha = Font.Height, margem = linha / 2;
        // Nome comprido alarga o painel, para não encostar no valor.
        int nomes = Linhas.Select(l => TextRenderer.MeasureText(l.Rotulo, Font).Width).DefaultIfEmpty(0).Max();
        ClientSize = new Size(Math.Max(linha * 9, nomes + linha * 3), Math.Max(textos, grafico ? 0 : 1) * linha + (grafico ? linha * 3 : 0) + margem);
        int x = Canto % 2 == 0 ? tela.Left + margem : tela.Right - Width - margem, y = Canto < 2 ? tela.Top + margem : tela.Bottom - Height - margem;
        if (!Visible) Show();
        // A cada volta, porque o jogo pode ter passado para a frente.
        SetWindowPos(Handle, new IntPtr(-1), x, y, 0, 0, 0x1 | 0x10);
        Invalidate();
    }

    // Só a parte que muda rápido.
    public void MostrarQuadros()
    {
        int n = Linhas.FindIndex(l => l.Id == "grafico"), linha = Font.Height;
        if (n >= 0) Invalidate(new Rectangle(0, linha / 4 + n * linha, ClientSize.Width, linha * 3));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        int linha = Font.Height, y = linha / 4, borda = linha / 3;
        if (Linhas.Count == 0) TextRenderer.DrawText(e.Graphics, "Nada marcado", Font, new Point(borda, y), Color.White);
        foreach (var l in Linhas)
        {
            if (l.Id == "grafico")
            {
                Grafico.Desenhar(e.Graphics, new Rectangle(borda, y, ClientSize.Width - 2 * borda, linha * 3 - linha / 4), Quadros.Skip(Quadros.Count - 600).ToList(), Color.LimeGreen, l.Escala);
                y += linha * 3;
                continue;
            }
            var area = new Rectangle(borda, y, ClientSize.Width - 2 * borda, linha);
            var cor = l.Id.StartsWith("gpu") || l.Id.StartsWith("vram") ? Color.LimeGreen : l.Id.StartsWith("cpu") || l.Id == "ram" ? Color.DeepSkyBlue : Color.Orange;
            TextRenderer.DrawText(e.Graphics, l.Rotulo, Font, area, cor, TextFormatFlags.Left | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
            TextRenderer.DrawText(e.Graphics, l.Escrever(l.Agora), Font, area, Color.White, TextFormatFlags.Right | TextFormatFlags.NoPadding);
            y += linha;
        }
    }
}

static class Grafico
{
    // De zero até a escala do sensor, que só cresce em degraus (o dobro) para o desenho não pular a cada valor; falha de leitura (NaN) vira um espaço.
    public static void Desenhar(Graphics g, Rectangle area, List<float> valores, Color cor, float escala, int pontos = 0)
    {
        var lidos = valores.Where(v => !float.IsNaN(v)).ToList();
        if (lidos.Count < 2) return;
        float maior = lidos.Max(), topo = escala, passo = area.Width / (float)(Math.Max(pontos, valores.Count) - 1); // com poucos dados, o desenho começa pela direita em vez de esticar
        while (topo < maior) topo *= 2;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var caneta = new Pen(cor, 1.5f))
        {
            var trecho = new List<PointF>();
            for (int i = 0; i <= valores.Count; i++)
            {
                if (i < valores.Count && !float.IsNaN(valores[i])) { trecho.Add(new PointF(area.Right - (valores.Count - 1 - i) * passo, area.Bottom - valores[i] / topo * area.Height)); continue; }
                if (trecho.Count > 1) g.DrawLines(caneta, trecho.ToArray());
                trecho.Clear();
            }
        }
        g.SmoothingMode = SmoothingMode.Default;
    }
}

// A aba: lista com valores ao vivo, gráfico do item selecionado e as opções do painel.
class Monitoramento
{
    [DllImport("user32.dll")]
    static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]
    static extern int GetWindowThreadProcessId(IntPtr janela, out int id);

    class Tela : Panel { public Tela() { DoubleBuffered = ResizeRedraw = true; } }

    static readonly Dictionary<string, Keys> Teclas = new Dictionary<string, Keys> {
        { "Ctrl+F10", Keys.Control | Keys.F10 }, { "Ctrl+Shift+M", Keys.Control | Keys.Shift | Keys.M }, { "F6", Keys.F6 }, { "F7", Keys.F7 }, { "F8", Keys.F8 },
        { "F9", Keys.F9 }, { "F10", Keys.F10 }, { "F11", Keys.F11 }, { "Insert", Keys.Insert }, { "Home", Keys.Home }, { "End", Keys.End } };

    public readonly List<Sensor> Sensores = Sistema.Sensores();
    public readonly Painel Painel = new Painel();
    readonly Pagina p;
    readonly Form janela;
    readonly Tela grafico = new Tela { Dock = DockStyle.Bottom, BackColor = Color.Black, ForeColor = Color.White, AccessibleName = "Gráfico do item selecionado" };
    readonly CheckBox mostrar = new CheckBox { AutoSize = true, AutoCheck = false, Margin = new Padding(6, 8, 12, 3) };
    readonly Button remover = new Button { AutoSize = true, Text = "Remover driver da CPU...", Visible = Sistema.DriverInstalado };
    readonly ComboBox tecla, canto, tamanho;
    readonly System.Windows.Forms.Timer relogio = new System.Windows.Forms.Timer { Interval = 1000, Enabled = true };
    readonly System.Windows.Forms.Timer rapido = new System.Windows.Forms.Timer { Interval = 50 }; // só com o painel no jogo
    int voltas;
    List<string> marcados;
    bool lendo, carregando = true, semAtalho, ligandoFps, ativando;
    static readonly string[] DeQuadro = { "fps", "low", "quadro", "grafico" }; // dependem do medidor de FPS
    int medido;
    public bool Ligado;
    public Action LigarTemperatura, LigarFps; // os testes trocam, para não pedir administrador

    public Monitoramento(Form janela, Pagina p)
    {
        this.janela = janela;
        this.p = p;
        grafico.Height = janela.DeviceDpi * 7 / 4;
        p.Lista.Parent.Controls.Add(grafico);
        grafico.Paint += (s, e) => DesenharGrafico(e.Graphics);

        // Primeira linha: atalho, canto e tamanho; o resto são os itens marcados.
        var salvo = Sistema.LerLinhas("monitor.txt");
        var opcoes = salvo.Length > 0 ? salvo[0].Split('|') : new string[0];
        marcados = salvo.Length > 0 ? salvo.Skip(1).ToList() : new List<string> { "fps", "low", "grafico", "gpu", "gputemp", "cpu", "ram" };

        p.Rodape.Controls.Clear(); // aqui os valores se atualizam sozinhos
        p.Rodape.Controls.Add(mostrar);
        tecla = Escolha("Atalho:", Teclas.Keys.ToArray(), opcoes, 0, 0);
        canto = Escolha("Canto:", new[] { "Em cima, à esquerda", "Em cima, à direita", "Embaixo, à esquerda", "Embaixo, à direita" }, opcoes, 1, 0);
        tamanho = Escolha("Tamanho:", new[] { "Pequeno", "Médio", "Grande" }, opcoes, 2, 1);
        p.Botao("Zerar mín/máx", () => { Sensores.ForEach(x => x.Zerar()); Atualizar(); });

        p.Rodape.Controls.Add(Visual.Botao(remover));
        mostrar.Click += (s, e) => Alternar(true);
        LigarFps = async () => await AtivarFps(true);
        LigarTemperatura = async () => await AtivarTemperatura();
        remover.Click += async (s, e) => await RemoverTemperatura();
        Painel.AoAtalho = () => Alternar();
        p.AoLer = () =>
        {
            carregando = true;
            marcados = marcados.Except(Sistema.Faltam()).ToList();
            foreach (ListViewItem l in p.Lista.Items) l.Checked = marcados.Contains(De(l).Id);
            carregando = false;
            Atualizar();
            // Marcada da última vez: liga ao abrir esta tela, e não com o programa, para não pedir administrador sem motivo.
            if (marcados.Contains("cputemp")) PedirTemperatura();
            if (ComFps && !Sistema.FpsAtivo) { var t = AtivarFps(false); }
        };
        p.Lista.ItemChecked += (s, e) => { if (carregando || !p.Lista.Enabled) return; marcados = p.Lista.CheckedItems.Cast<ListViewItem>().Select(l => De(l).Id).ToList(); Salvar(); AoMarcar(De(e.Item).Id, e.Item.Checked); };
        p.Lista.SelectedIndexChanged += (s, e) => grafico.Invalidate();
        relogio.Tick += async (s, e) => await Ler();
        rapido.Tick += (s, e) => LerQuadros();
        Thread.CurrentThread.Priority = ThreadPriority.AboveNormal; // o painel não engasga com o processador cheio
        janela.FormClosed += (s, e) => { relogio.Dispose(); rapido.Dispose(); Painel.Dona.Dispose(); Painel.Dispose(); };
        carregando = false;
        Aplicar();
    }

    // A lista não mostra o que o PC não informa, então a posição nela não serve.
    Sensor De(ListViewItem l) { return Sensores.Single(x => x.Nome == l.Text); }

    ComboBox Escolha(string titulo, string[] itens, string[] salvas, int posicao, int padrao)
    {
        var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = titulo.TrimEnd(':'), Width = janela.DeviceDpi * (itens.Max(i => i.Length) + 5) / 13 };
        c.Items.AddRange(itens);
        int n = posicao < salvas.Length ? Array.IndexOf(itens, salvas[posicao]) : -1;
        c.SelectedIndex = n < 0 ? padrao : n; // arquivo antigo ou editado à mão
        c.SelectedIndexChanged += (s, e) => { Aplicar(); Salvar(); };
        p.Rodape.Controls.Add(new Label { Text = titulo, AutoSize = true, Margin = new Padding(6, 8, 0, 3) });
        p.Rodape.Controls.Add(c);
        return c;
    }

    void Salvar() { Sistema.SalvarLinhas("monitor.txt", new[] { tecla.Text + "|" + canto.Text + "|" + tamanho.Text }.Concat(marcados)); }

    void Aplicar()
    {
        semAtalho = !Painel.Atalho(Teclas[tecla.Text]);
        Painel.Canto = canto.SelectedIndex;
        Painel.Font = new Font("Segoe UI", new[] { 10, 14, 19 }[tamanho.SelectedIndex], FontStyle.Bold);
        Atualizar();
    }

    bool ComFps { get { return marcados.Any(DeQuadro.Contains); } }

    // Marcar liga o que o item precisa; desmarcar desliga, para não gastar à toa.
    void AoMarcar(string id, bool sim)
    {
        if (id == "cputemp") { if (sim) PedirTemperatura(); else Sistema.PararTemperatura(); }
        else if (sim && DeQuadro.Contains(id) && !Sistema.FpsAtivo) janela.BeginInvoke(new Action(() => LigarFps()));
        else if (!ComFps) Sistema.PararFps();
        rapido.Enabled = Ligado && ComFps;
        Atualizar();
    }

    // Pelo atalho nunca pede administrador: a janela do Windows tiraria você do jogo.
    public void Alternar(bool pedirAdmin = false)
    {
        Ligado = !Ligado;
        rapido.Enabled = Ligado && ComFps;
        Atualizar();
        if (Ligado && ComFps && !Sistema.FpsAtivo) { var t = AtivarFps(pedirAdmin); }
    }

    async Task AtivarFps(bool pedirAdmin)
    {
        if (ligandoFps) return;
        ligandoFps = true;
        string erro = null;
        try { await Task.Run(() => Sistema.AtivarFps(pedirAdmin)); }
        catch (Exception x) { erro = x.Message; }
        ligandoFps = false;
        if (janela.IsDisposed) return;
        if (erro == null && ComFps && Sistema.FpsParado) { await AtivarFps(pedirAdmin); return; } // desmarcou e marcou de novo enquanto ligava
        if (erro != null && pedirAdmin) Marcar(false, DeQuadro);
        Atualizar();
        if (erro != null && pedirAdmin) MessageBox.Show(janela, "O FPS não foi ligado: " + erro, janela.Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    // Depois que a lista terminar de marcar o item: uma pergunta no meio disso travaria o clique.
    void PedirTemperatura()
    {
        if (!ativando && !Sistema.TemperaturaAtiva) janela.BeginInvoke(new Action(() => LigarTemperatura()));
    }

    void Marcar(bool sim, params string[] ids)
    {
        foreach (ListViewItem l in p.Lista.Items) if (ids.Contains(De(l).Id)) l.Checked = sim;
    }

    async Task AtivarTemperatura()
    {
        if (Sistema.FaltaBaixar && MessageBox.Show(janela, "A temperatura da CPU precisa do driver PawnIO.\n\n• Código aberto, usado pelo LibreHardwareMonitor e pelo FanControl\n• Vem do GitHub oficial (3,5 MB) e é conferido antes de instalar\n• Pede administrador\n\nATENÇÃO: alguns anti-cheats, como o da FACEIT, bloqueiam este driver. Em PC da empresa, consulte a TI.\n\nSe mudar de ideia, use \"Remover driver da CPU\" nesta tela.\n\nBaixar e instalar?",
            janela.Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) { Marcar(false, "cputemp"); return; }
        await MexerNoDriver(Sistema.AtivarTemperatura, true, "A temperatura da CPU não foi ligada: ");
    }

    async Task RemoverTemperatura()
    {
        if (MessageBox.Show(janela, "Remover o driver PawnIO deste PC?\n\nA temperatura da CPU some daqui e de outros programas que usam o mesmo driver, como o FanControl. O resto continua funcionando.",
            janela.Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        await MexerNoDriver(Sistema.RemoverTemperatura, false, "O driver não foi removido: ");
    }

    // No fim, marcado quer dizer que a temperatura está mesmo ligada.
    async Task MexerNoDriver(Action acao, bool marcar, string falha)
    {
        ativando = true;
        Atualizar();
        string erro = null;
        try { await Task.Run(acao); }
        catch (Exception x) { erro = x.Message; }
        ativando = false;
        if (janela.IsDisposed) return;
        if (marcar && !marcados.Contains("cputemp")) { Sistema.PararTemperatura(); Atualizar(); return; } // desmarcou enquanto ligava
        Marcar(marcar && erro == null, "cputemp");
        Atualizar();
        if (erro != null) MessageBox.Show(janela, falha + erro, janela.Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    public async Task Ler()
    {
        // Só gasta processador se alguém está vendo.
        bool vendo = p.Lista.Visible && janela.WindowState != FormWindowState.Minimized && !Sistema.Economizando;
        if (lendo || !Ligado && !vendo) return;
        var so = vendo ? null : marcados; // só com o painel do jogo, lê apenas o que ele mostra
        lendo = true;
        try
        {
            int id;
            GetWindowThreadProcessId(GetForegroundWindow(), out id);
            if (id != 0 && id != Process.GetCurrentProcess().Id) medido = id; // com o Otimizador na frente, continua no último programa
            Sistema.MedirPrograma(medido);
            var tempos = new List<float>();
            var faltam = new List<string>();
            var lidos = await Task.Run(() =>
            {
                faltam = Sistema.Faltam();
                var r = Sistema.LerSensores(so);
                if (so == null || so.Any(DeQuadro.Contains)) tempos = Sistema.TemposDeQuadro(medido);
                Sistema.CalcularFps(tempos, r);
                return r;
            });
            if (janela.IsDisposed) return;
            marcados = marcados.Except(faltam).ToList();
            Receber(lidos, tempos);
        }
        finally { lendo = false; }
    }

    // O gráfico anda 20 vezes por segundo; os números, duas, senão ninguém consegue ler.
    void LerQuadros()
    {
        Painel.Quadros = Sistema.TemposDeQuadro(medido, 10);
        Painel.MostrarQuadros();
        if (++voltas % 10 != 0) return;
        var r = new Dictionary<string, float>();
        Sistema.CalcularFps(Painel.Quadros, r);
        foreach (var s in Sensores.Where(s => s.Id == "fps" || s.Id == "quadro")) { float v; s.Agora = r.TryGetValue(s.Id, out v) ? v : float.NaN; }
        Painel.Invalidate();
    }

    public void Receber(Dictionary<string, float> lidos, List<float> tempos)
    {
        foreach (var s in Sensores) { float v; s.Anotar(lidos.TryGetValue(s.Id, out v) ? v : float.NaN); }
        if (!Ligado) Painel.Quadros = tempos;
        Atualizar();
    }

    void Atualizar()
    {
        if (carregando) return;
        foreach (ListViewItem l in p.Lista.Items)
        {
            var s = De(l);
            if (s.Id == "grafico") continue;
            var textos = new[] { ativando && s.Id == "cputemp" ? "Aguarde..." : s.Escrever(s.Agora), s.Escrever(s.Minimo), s.Escrever(s.Maximo) };
            for (int i = 0; i < 3; i++) if (l.SubItems[i + 1].Text != textos[i]) l.SubItems[i + 1].Text = textos[i]; // só o que mudou, para não piscar
        }
        grafico.Invalidate();
        mostrar.Checked = Ligado;
        mostrar.Text = "Mostrar no jogo" + (semAtalho ? " (atalho em uso)" : " (" + tecla.Text + ")");
        remover.Enabled = !ativando;
        remover.Visible = Sistema.DriverInstalado;
        Painel.Linhas = Sensores.Where(s => marcados.Contains(s.Id)).OrderBy(s => s.Id == "grafico").ToList(); // o gráfico fica embaixo
        if (Ligado) Painel.Mostrar(Screen.FromHandle(GetForegroundWindow()).Bounds);
        else if (Painel.Visible) Painel.Hide();
    }

    void DesenharGrafico(Graphics g)
    {
        var s = p.Lista.SelectedIndices.Count > 0 ? De(p.Lista.SelectedItems[0]) : Sensores.Single(x => x.Id == "gpu");
        if (s.Id == "grafico") s = Sensores.Single(x => x.Id == "quadro");
        int m = janela.Font.Height;
        TextRenderer.DrawText(g, s.Nome + ": " + s.Escrever(s.Agora) + "   (últimos 5 minutos)", janela.Font, new Point(m / 2, m / 4), Color.White);
        Grafico.Desenhar(g, new Rectangle(m / 2, m * 3 / 2, grafico.Width - m, grafico.Height - m * 2), s.Historico, Color.LimeGreen, s.Escala, 300);
    }
}

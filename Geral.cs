// Visão geral do PC: peças, frequências e o que dá para melhorar. Só lê; não muda nada.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows.Forms;

static partial class Sistema
{
    const string Bom = "OK", Melhorar = "Pode melhorar";

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern bool EnumDisplaySettingsW(string monitor, int modo, byte[] devmode);

    static List<ManagementObject> Wmi(string consulta, string espaco = @"root\cimv2")
    {
        using (var b = new ManagementObjectSearcher(espaco, consulta)) return b.Get().Cast<ManagementObject>().ToList();
    }

    static string Texto(ManagementObject o, string campo) { return Convert.ToString(o[campo]).Trim(); }
    static long Numero(ManagementObject o, string campo) { return Convert.ToInt64(o[campo] ?? 0); }
    static DateTime Data(ManagementObject o, string campo) { return ManagementDateTimeConverter.ToDateTime(Texto(o, campo)); }
    static string GB(double bytes) { return (bytes / 1073741824).ToString("N0") + " GB"; }

    static Item Linha(string nome, string valor, string situacao, string dica) { return new Item { Nome = nome, Status = valor, Detalhe = situacao, Extra = dica }; }

    // Em outros PCs (ou máquina virtual) o Windows pode não informar uma peça; as outras linhas continuam aparecendo.
    static IEnumerable<Item> Tentar(string nome, Func<IEnumerable<Item>> ler)
    {
        try { return ler().ToList(); }
        catch (Exception) { return new[] { Linha(nome, "O Windows não informou", "", "") }; }
    }

    public static List<Item> VisaoGeral()
    {
        return Tentar("Windows", LerWindows).Concat(Tentar("Processador", LerProcessador)).Concat(Tentar("Placa de vídeo", LerVideo)).Concat(Tentar("Monitor", LerMonitores))
            .Concat(Tentar("Memória RAM", LerMemoria)).Concat(Tentar("Disco", LerDiscos)).Concat(Tentar("Placa-mãe", LerPlaca)).Concat(Tentar("Energia", LerEnergia)).ToList();
    }

    // hh:mm:ss; depois de um dia, as horas continuam somando (26:05:00).
    public static string Duracao(TimeSpan t) { return ((int)t.TotalHours).ToString("00") + t.ToString(@"\:mm\:ss"); }
    public static TimeSpan LigadoHa { get { return TimeSpan.FromMilliseconds(GetTickCount64()); } }

    static IEnumerable<Item> LerWindows()
    {
        yield return Linha("Windows", EsteWindows + " (" + Build + (Environment.Is64BitOperatingSystem ? ", 64 bits)" : ", 32 bits)"), Bom, "");
        var ligado = LigadoHa;
        yield return Linha("Ligado há", Duracao(ligado), ligado.TotalDays >= 7 ? Melhorar : Bom,
            ligado.TotalDays >= 7 ? "Reinicie o PC. Só desligar não basta." : "");
    }

    static IEnumerable<Item> LerProcessador()
    {
        // Só os campos usados: "*" inclui a carga do processador, que o Windows leva 1 segundo para medir.
        var c = Wmi("SELECT Name, NumberOfCores, NumberOfLogicalProcessors, MaxClockSpeed FROM Win32_Processor")[0];
        yield return Linha("Processador", Regex.Replace(Texto(c, "Name"), @"\((R|TM)\)|\s{2,}", " ").Replace("  ", " "), Bom, "");
        yield return Linha("Núcleos", Numero(c, "NumberOfCores") + " núcleos, " + Numero(c, "NumberOfLogicalProcessors") + " threads", Bom, "");
        double ghz = Numero(c, "MaxClockSpeed") / 1000.0;
        string agora = "";
        try { agora = (ghz * Numero(Wmi("SELECT PercentProcessorPerformance FROM Win32_PerfFormattedData_Counters_ProcessorInformation WHERE Name='_Total'")[0], "PercentProcessorPerformance") / 100).ToString("N1") + " GHz agora; "; }
        catch (Exception) { } // contador desligado neste PC
        yield return Linha("Frequência do processador", agora + "base " + ghz.ToString("N1") + " GHz", Bom,
            "Varia com o uso. Abaixo da base durante um jogo pode ser calor.");
    }

    static IEnumerable<Item> LerVideo()
    {
        foreach (var v in Wmi("SELECT * FROM Win32_VideoController").Where(v => Texto(v, "PNPDeviceID").StartsWith("PCI")))
        {
            string nome = Texto(v, "Name");
            long memoria = Numero(v, "AdapterRAM");
            // O Windows limita AdapterRAM a 4 GB; o valor inteiro fica no registro do driver.
            const string classe = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}\";
            for (int i = 0; i < 10; i++)
                if (nome.Equals(LerMaquina(classe + i.ToString("0000"), "DriverDesc")))
                    memoria = Convert.ToInt64(LerMaquina(classe + i.ToString("0000"), "HardwareInformation.qwMemorySize") ?? memoria);
            yield return Linha("Placa de vídeo", nome + (memoria > 0 ? ", " + GB(memoria) : ""), Bom, "");
            bool basico = nome.Contains("Microsoft") || nome.Contains("Básic");
            var data = Data(v, "DriverDate");
            bool velho = data < DateTime.Now.AddYears(-1);
            yield return Linha("Driver de vídeo", data.ToString("dd/MM/yyyy") + " (versão " + Texto(v, "DriverVersion") + ")", basico || velho ? Melhorar : Bom,
                basico ? "Falta o driver certo. Baixe no site da AMD, NVIDIA ou Intel."
                : velho ? "Tem mais de 1 ano. Atualize no site da AMD, NVIDIA ou Intel." : "");
        }
    }

    static IEnumerable<Item> LerMonitores()
    {
        int n = 0;
        foreach (var tela in Screen.AllScreens)
        {
            var m = new byte[220]; // DEVMODEW: tamanho em 68, largura em 172, altura em 176, frequência em 184
            m[68] = 220;
            if (!EnumDisplaySettingsW(tela.DeviceName, -1, m)) continue;
            int largura = BitConverter.ToInt32(m, 172), altura = BitConverter.ToInt32(m, 176), hz = BitConverter.ToInt32(m, 184), maximo = hz;
            for (int i = 0; EnumDisplaySettingsW(tela.DeviceName, i, m); i++)
                if (BitConverter.ToInt32(m, 172) == largura && BitConverter.ToInt32(m, 176) == altura) maximo = Math.Max(maximo, BitConverter.ToInt32(m, 184));
            bool abaixo = maximo > hz + 1;
            yield return Linha("Monitor " + ++n, largura + " x " + altura + " a " + hz + " Hz", abaixo ? Melhorar : Bom, abaixo
                ? "Aceita " + maximo + " Hz. Mude em Configurações > Sistema > Tela > Tela avançada."
                : "Já está na frequência máxima.");
        }
    }

    // ---------- Memória ----------

    static readonly Dictionary<long, string> TiposMemoria = new Dictionary<long, string> { { 24, "DDR3" }, { 26, "DDR4" }, { 34, "DDR5" }, { 29, "LPDDR3" }, { 30, "LPDDR4" }, { 35, "LPDDR5" } };

    static IEnumerable<Item> LerMemoria()
    {
        var pentes = Wmi("SELECT * FROM Win32_PhysicalMemory");
        if (pentes.Count == 0) throw new InvalidOperationException();
        double total = pentes.Sum(p => (double)Numero(p, "Capacity"));
        string tipo;
        if (!TiposMemoria.TryGetValue(Numero(pentes[0], "SMBIOSMemoryType"), out tipo)) tipo = "tipo desconhecido";
        yield return Linha("Memória RAM", GB(total) + " " + tipo, total < 15e9 ? Melhorar : Bom, total < 15e9 ? "Para jogos, o ideal é 16 GB." : "Boa para jogos.");

        int encaixes = (int)Wmi("SELECT * FROM Win32_PhysicalMemoryArray WHERE Use=3").Sum(a => Numero(a, "MemoryDevices"));
        bool soldada = tipo.StartsWith("LP"), livre = encaixes > pentes.Count;
        yield return Linha("Pentes de memória", pentes.Count + (pentes.Count == 1 ? " pente" : " pentes") + " (" + string.Join(" + ", pentes.Select(p => GB(Numero(p, "Capacity")))) + ")"
            + (soldada || encaixes == 0 ? "" : ", " + encaixes + " encaixes"), pentes.Count == 1 && !soldada ? Melhorar : Bom,
            pentes.Count == 1 && !soldada ? (livre ? "Adicione um pente " + tipo + " igual" : "Troque por dois pentes iguais") + ": ativa o canal duplo e ajuda muito em jogos."
            : pentes.Count > 1 && !soldada ? "Pentes iguais nos encaixes certos ativam o canal duplo." : "");

        // O pente mais lento dita a velocidade de todos.
        var lento = pentes.OrderBy(p => Numero(p, "ConfiguredClockSpeed")).First();
        int atual = (int)Numero(lento, "ConfiguredClockSpeed"), mv = (int)Numero(lento, "ConfiguredVoltage");
        yield return Linha("Frequência da memória", atual == 0 ? "O Windows não informou" : atual + " MHz" + (mv > 0 ? " a " + (mv / 1000.0).ToString("N2") + " V" : ""), Bom, "");
    }

    // ---------- Disco, placa-mãe e energia ----------

    static IEnumerable<Item> LerDiscos()
    {
        foreach (var d in Wmi("SELECT * FROM MSFT_PhysicalDisk", @"root\Microsoft\Windows\Storage").Where(d => Numero(d, "BusType") != 7)) // 7 = USB
        {
            long midia = Numero(d, "MediaType"), saude = Numero(d, "HealthStatus");
            string tipo = Numero(d, "BusType") == 17 ? "SSD NVMe" : midia == 4 ? "SSD SATA" : midia == 3 ? "HD" : "tipo não informado";
            bool ruim = saude == 1 || saude == 2;
            yield return Linha("Disco", Texto(d, "FriendlyName") + ", " + (Numero(d, "Size") / 1e9).ToString("N0") + " GB, " + tipo, ruim || tipo == "HD" ? Melhorar : Bom,
                ruim ? "Disco com defeito. Copie seus arquivos agora e troque o disco."
                : tipo == "HD" ? "Um SSD abre o Windows e os jogos bem mais rápido." : "");
        }
        var c = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory));
        bool cheio = c.AvailableFreeSpace < c.TotalSize * 0.15;
        yield return Linha("Espaço livre em " + c.Name.TrimEnd('\\'), GB(c.AvailableFreeSpace) + " de " + GB(c.TotalSize), cheio ? Melhorar : Bom, cheio ? "Quase cheio, e isso deixa o PC lento. Use a \"Limpeza\"." : "");
    }

    static IEnumerable<Item> LerPlaca()
    {
        var p = Wmi("SELECT * FROM Win32_BaseBoard")[0];
        var b = Wmi("SELECT * FROM Win32_BIOS")[0];
        yield return Linha("Placa-mãe", Texto(p, "Manufacturer") + " " + Texto(p, "Product"), Bom, "");
        yield return Linha("BIOS", "versão " + Texto(b, "SMBIOSBIOSVersion") + ", de " + Data(b, "ReleaseDate").ToString("dd/MM/yyyy"), Bom,
            "Só atualize se precisar: falta de luz no meio pode estragar a placa.");
    }

    static IEnumerable<Item> LerEnergia()
    {
        bool maximo = DesempenhoMaximoAtivo();
        yield return Linha("Plano de energia", maximo ? "Desempenho Máximo" : "Outro plano", maximo ? Bom : Melhorar, maximo ? "" : "Marque \"Desempenho Máximo\" em \"Jogo e turbo\". Gasta mais bateria.");
    }

    // Texto do quadro de baixo quando nenhuma linha está selecionada.
    public static string Recomendacoes(List<Item> itens)
    {
        var dicas = itens.Where(i => i.Detalhe == Melhorar).Select(i => "• " + i.Nome + ": " + i.Extra).ToList();
        return dicas.Count == 0 ? "Tudo certo neste PC." : "O QUE MELHORAR\r\n" + string.Join("\r\n", dicas);
    }
}

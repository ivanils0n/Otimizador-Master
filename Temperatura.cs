// Temperatura do processador, pelo PawnIO (https://pawnio.eu): driver de código aberto que só aceita módulos assinados pelo autor.
// O WinRing0, comum em outros programas, fica de fora por ter falha de segurança conhecida.
// Só o administrador fala com o driver: um segundo processo lê e escreve na memória que o medidor de FPS já usa.
using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32.SafeHandles;

static partial class Sistema
{
    // Versões fixas, com o SHA-256 publicado pelo GitHub: arquivo trocado no caminho é recusado.
    const string UrlDriver = "https://github.com/namazso/PawnIO.Setup/releases/download/2.2.0/PawnIO_setup.exe", ShaDriver = "1f519a22e47187f70a1379a48ca604981c4fcf694f4e65b734aaa74a9fba3032";
    const string UrlModulos = "https://github.com/namazso/PawnIO.Modules/releases/download/0.2.12/release_0_2_12.zip", ShaModulos = "09698897ce19b92f1043a2e322cfcf0b1fe823e0b576971b178a65244fb0af9d";
    const int Temperatura = 32, TemperaturaEm = 40, PararLeitor = 48, PararMedidor = 52; // posições livres da memória compartilhada

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFileW(string nome, uint acesso, int partilha, IntPtr seguranca, int modo, int opcoes, IntPtr modelo);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(SafeFileHandle driver, uint codigo, byte[] entrada, int bytesEntrada, long[] saida, int bytesSaida, out int lidos, IntPtr assincrono);

    static Process termometro;

    static readonly bool Intel = Regex.IsMatch(Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER") ?? "", "GenuineIntel");
    // null em processador sem módulo (ARM, por exemplo).
    public static readonly string ModuloCpu = Intel ? "IntelMSR.bin" : Regex.IsMatch(Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER") ?? "", "AuthenticAMD") ? "AMDFamily17.bin" : null;

    public static bool TemperaturaAtiva { get { return termometro != null && !termometro.HasExited && quadros.ReadInt32(PararLeitor) == 0; } }
    public static void PararTemperatura() { PrepararFps(); quadros.Write(PararLeitor, 1); }
    public static bool DriverInstalado { get { return LerMaquina(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO", "DisplayVersion") != null; } }
    public static bool FaltaBaixar { get { return !DriverInstalado || !File.Exists(Dados(ModuloCpu)); } }

    static float TemperaturaCpu()
    {
        if (quadros == null || Stopwatch.GetTimestamp() - quadros.ReadInt64(TemperaturaEm) > 5 * Stopwatch.Frequency) return float.NaN; // o leitor parou
        return quadros.ReadSingle(Temperatura);
    }

    public static void Conferir(Stream dados, string sha)
    {
        using (var s = SHA256.Create())
            if (BitConverter.ToString(s.ComputeHash(dados)).Replace("-", "").ToLowerInvariant() != sha) throw new Exception("O arquivo baixado não é o original. Nada foi instalado.");
    }

    static byte[] Baixar(string url, string sha)
    {
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        using (var w = new WebClient())
        {
            var dados = w.DownloadData(url);
            Conferir(new MemoryStream(dados), sha);
            return dados;
        }
    }

    public static void AtivarTemperatura()
    {
        if (TemperaturaAtiva) return;
        PrepararFps();
        if (termometro != null) termometro.WaitForExit(5000); // acabou de ser desligado: espera sair antes de abrir outro
        quadros.Write(PararLeitor, 0);
        string modulo = Dados(ModuloCpu), instalador = "";
        if (!File.Exists(modulo))
            using (var zip = new ZipArchive(new MemoryStream(Baixar(UrlModulos, ShaModulos))))
            using (var copia = new MemoryStream())
            {
                var item = zip.Entries.FirstOrDefault(e => e.Name == ModuloCpu);
                if (item == null) throw new Exception("O pacote baixado não tem o módulo deste processador.");
                using (var s = item.Open()) s.CopyTo(copia);
                File.WriteAllBytes(modulo, copia.ToArray());
            }
        FileStream preso = null;
        try
        {
            if (!DriverInstalado)
            {
                instalador = Path.Combine(Path.GetTempPath(), "PawnIO_setup.exe");
                File.WriteAllBytes(instalador, Baixar(UrlDriver, ShaDriver));
                // Aberto até o fim e conferido de novo: ninguém troca o arquivo antes de ele rodar como administrador.
                preso = File.Open(instalador, FileMode.Open, FileAccess.Read, FileShare.Read);
                Conferir(preso, ShaDriver);
            }
            termometro = Process.Start(new ProcessStartInfo(Application.ExecutablePath, "--temperatura " + Process.GetCurrentProcess().Id + " \"" + modulo + "\" \"" + instalador + "\"") { Verb = "runas", UseShellExecute = true });
            var espera = Stopwatch.StartNew();
            while (float.IsNaN(TemperaturaCpu()))
            {
                if (termometro.WaitForExit(250))
                    throw new Exception(termometro.ExitCode == 2 ? "o instalador do driver falhou." : termometro.ExitCode == 3 ? "o driver não respondeu. Reinicie o PC e tente de novo." : termometro.ExitCode == 4 ? "este processador não é compatível." : "o processador não informou a temperatura.");
                if (espera.Elapsed.TotalSeconds > (instalador == "" ? 20 : 180)) throw new Exception("o driver demorou demais. Reinicie o PC e tente de novo.");
            }
        }
        finally { if (preso != null) { preso.Dispose(); try { File.Delete(instalador); } catch (IOException) { } } }
    }

    // Usa o desinstalador que o próprio driver registrou no Windows, o mesmo da tela de Aplicativos.
    public static void RemoverTemperatura()
    {
        const string chave = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO";
        var comando = SepararLinha(Convert.ToString(LerMaquina(chave, "QuietUninstallString") ?? LerMaquina(chave, "UninstallString")));
        if (comando[0] == "") throw new Exception("não achei o desinstalador. Use Configurações > Aplicativos > PawnIO.");
        PararTemperatura(); // o driver não sai enquanto o leitor o usa
        if (termometro != null) termometro.WaitForExit(5000);
        using (var p = Process.Start(new ProcessStartInfo(comando[0], comando[1]) { Verb = "runas", UseShellExecute = true })) p.WaitForExit();
        for (int i = 0; i < 40 && DriverInstalado; i++) Thread.Sleep(250); // o desinstalador pode terminar por outro processo
        if (DriverInstalado) throw new Exception("o driver continua instalado. Reinicie o PC e tente de novo.");
        File.Delete(Dados(ModuloCpu));
    }

    // O leitor, como administrador: instala o driver se for preciso e lê até o Otimizador fechar.
    public static int ServirTemperatura(int janela, string modulo, string instalador)
    {
        Process dono;
        try { dono = Process.GetProcessById(janela); } catch (ArgumentException) { return 0; }
        if (instalador != "")
            using (var p = Process.Start(new ProcessStartInfo(instalador, "-install -silent") { UseShellExecute = false }))
            {
                p.WaitForExit();
                if (p.ExitCode != 0 && p.ExitCode != 3010) return 2; // 3010 = instalado, falta reiniciar
            }
        SafeFileHandle driver = null;
        for (int i = 0; i < (instalador == "" ? 1 : 20); i++) // recém-instalado, ele leva um instante para aparecer
        {
            if (i > 0) Thread.Sleep(250);
            driver = CreateFileW(@"\\?\GLOBALROOT\Device\PawnIO", 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
            if (!driver.IsInvalid) break;
        }
        if (driver.IsInvalid) return 3;
        using (driver)
        {
            var m = File.ReadAllBytes(modulo);
            int lidos;
            if (!DeviceIoControl(driver, 41394u << 16 | 0x821 << 2, m, m.Length, null, 0, out lidos, IntPtr.Zero)) return 4;
            PrepararFps();
            string nome = Intel ? "" : Texto(Wmi("SELECT Name FROM Win32_Processor")[0], "Name");
            int falhas = 0;
            Enxugar();
            do
            {
                float t = Intel ? TemperaturaIntel(Consultar(driver, "ioctl_read_msr", 0x1A2), Consultar(driver, "ioctl_read_msr", 0x1B1)) : LerRyzen(driver, nome);
                if (float.IsNaN(t)) { if (++falhas >= 5) return 5; continue; } // o "continue" também passa pela espera de 1 s
                falhas = 0;
                quadros.Write(Temperatura, t);
                quadros.Write(TemperaturaEm, Stopwatch.GetTimestamp());
            } while (!dono.WaitForExit(1000) && quadros.ReadInt32(PararLeitor) == 0);
            return 0;
        }
    }

    // Só leitura. null se o driver recusou.
    static long? Consultar(SafeFileHandle driver, string funcao, long endereco)
    {
        var entrada = new byte[40]; // nome em 32 bytes e o endereço
        Encoding.ASCII.GetBytes(funcao).CopyTo(entrada, 0);
        BitConverter.GetBytes(endereco).CopyTo(entrada, 32);
        var saida = new long[1];
        int lidos;
        return DeviceIoControl(driver, 41394u << 16 | 0x841 << 2, entrada, 40, saida, 8, out lidos, IntPtr.Zero) && lidos == 8 ? saida[0] : (long?)null;
    }

    static float LerRyzen(SafeFileHandle driver, string nome)
    {
        // Combinado entre os programas de monitoramento, para um não atrapalhar a leitura do outro.
        using (var vez = new Mutex(false, "Global\\Access_PCI"))
        {
            try { if (!vez.WaitOne(500)) return float.NaN; } catch (AbandonedMutexException) { }
            try { return TemperaturaRyzen(Consultar(driver, "ioctl_read_smn", 0x59800), nome); }
            finally { vez.ReleaseMutex(); }
        }
    }

    // O chip informa quantos graus faltam para o limite dele. O bit 31 diz se a leitura vale.
    public static float TemperaturaIntel(long? limite, long? estado)
    {
        if (limite == null || estado == null || (estado & 0x80000000L) == 0) return float.NaN;
        return ((limite.Value >> 16) & 0xFF) - ((estado.Value >> 16) & 0x7F);
    }

    // Em oitavos de grau; alguns modelos somam um valor fixo, conforme o k10temp do Linux.
    public static float TemperaturaRyzen(long? registro, string nome)
    {
        if (registro == null || registro == 0) return float.NaN;
        long r = registro.Value;
        float t = ((r >> 21) & 0x7FF) / 8f;
        if ((r & 0x80000) != 0 || (r & 0x30000) == 0x30000) t -= 49;
        return t - (Regex.IsMatch(nome, "1[678]00X") ? 20 : Regex.IsMatch(nome, "Threadripper [12]9") ? 27 : nome.Contains("2700X") ? 10 : 0);
    }
}

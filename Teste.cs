// Teste sem efeito no sistema: só lê as listas, grava numa chave própria e fecha um processo criado aqui.
// & "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /codepage:65001 /r:System.IO.Compression.dll /main:Teste /out:Teste.exe Teste.cs Otimizador.cs Extras.cs Turbo.cs Jogo.cs Prioridade.cs Geral.cs Monitor.cs Temperatura.cs Vigia.cs Tela.cs ; .\Teste.exe
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

static class Teste
{
    const string Chave = @"Software\OtimizadorTeste";

    static void Verificar(bool ok, string nome)
    {
        Console.WriteLine((ok ? "ok     " : "FALHOU ") + nome);
        if (!ok) Environment.ExitCode = 1;
    }

    static object Lido(string valor)
    {
        using (var k = Registry.CurrentUser.OpenSubKey(Chave)) return k.GetValue(valor);
    }

    [System.Runtime.InteropServices.DllImport("gdi32.dll")]
    static extern int D3DKMTGetProcessSchedulingPriorityClass(IntPtr processo, out int classe);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    static extern bool GetProcessInformation(IntPtr processo, int tipo, ref int valor, int tamanho);
    [DllImport("kernel32.dll")] static extern bool GetProcessInformation(IntPtr processo, int tipo, [In, Out] int[] valores, int tamanho);

    static int Ps(string comando, string entrada)
    {
        var info = new ProcessStartInfo("powershell.exe", "-NoProfile -Command \"" + comando + "\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true };
        using (var p = Process.Start(info)) { p.StandardInput.Write(entrada); p.StandardInput.Close(); p.WaitForExit(); return p.ExitCode; }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowExW(IntPtr dentro, IntPtr depois, string classe, string titulo);
    [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(IntPtr janela, out int id);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowTextW(IntPtr janela, System.Text.StringBuilder texto, int tamanho);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern int GetWindowLongW(IntPtr janela, int campo);
    [DllImport("user32.dll")] static extern IntPtr GetDlgItem(IntPtr janela, int id);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr janela, out Rectangle area);
    [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr janela, IntPtr hdc, int opcoes);
    [DllImport("user32.dll")] static extern bool PostMessageW(IntPtr janela, int mensagem, IntPtr w, IntPtr l);

    // Quanto da área do controle o Windows mandou repintar de uma vez (0 a 1).
    class Pintura : NativeWindow
    {
        [DllImport("user32.dll")] static extern bool GetUpdateRect(IntPtr janela, out Rectangle area, bool apagar);
        public double Maior;
        readonly Size tamanho;
        public Pintura(Control c) { tamanho = c.ClientSize; AssignHandle(c.Handle); }
        protected override void WndProc(ref Message m)
        {
            Rectangle r; // Width e Height trazem a direita e o fundo
            if (m.Msg == 0x0F && GetUpdateRect(m.HWnd, out r, false)) Maior = Math.Max(Maior, (double)(r.Width - r.X) * (r.Height - r.Y) / (tamanho.Width * tamanho.Height));
            base.WndProc(ref m);
        }
    }

    static Control Achar(Control c, string nome) { return c.AccessibleName == nome ? c : c.Controls.Cast<Control>().Select(x => Achar(x, nome)).FirstOrDefault(x => x != null); }

    // Programas e desinstaladores falsos, em chave e pasta criadas aqui.
    static void TestarProgramas()
    {
        const string chave = Chave + @"\Programas";
        string pasta = Path.Combine(Path.GetTempPath(), "otimizador programa " + Process.GetCurrentProcess().Id);
        Directory.CreateDirectory(pasta);
        try
        {
            // O primeiro sai na hora e deixa outro processo removendo, como muitos desinstaladores fazem.
            File.WriteAllText(pasta + "\\sai.cmd", "@start \"\" /b cmd /c \"ping -n 5 127.0.0.1 >nul & reg delete HKCU\\" + chave + "\\Sai /f >nul\"\r\n@exit");
            File.WriteAllText(pasta + "\\fica.cmd", "@exit");
            Action<string, string, string, object> criar = (sub, nome, extra, valor) =>
            {
                using (var k = Registry.CurrentUser.CreateSubKey(chave + "\\" + sub))
                {
                    k.SetValue("DisplayName", nome);
                    k.SetValue("UninstallString", "\"" + pasta + "\\" + sub + ".cmd\"");
                    if (extra != null) k.SetValue(extra, valor);
                }
            };
            criar("Sai", "Programa A", "EstimatedSize", 5120);
            criar("Fica", "Realtek Audio Driver", null, null);
            criar("Oculto", "Peça interna", "SystemComponent", 1);
            criar("Edge", "Microsoft Edge", null, null);
            Func<List<Item>> ler = () => Sistema.Programas(RegistryHive.CurrentUser, RegistryView.Default, chave).OrderBy(i => i.Nome).ToList();
            var itens = ler();
            Verificar(itens.Count == 2 && itens[0].Detalhe == "Programa, 5 MB" && itens[0].Status == "" && itens[1].Status == "Com cuidado", "programas comuns, sem os ocultos e o Edge");
            Verificar(Sistema.Desinstalar(itens[0]) == null && ler().Count == 1, "desinstalar programa espera o processo auxiliar");
            string aviso = Sistema.Desinstalar(itens[1]);
            Verificar(aviso != null && aviso.Contains("continua instalado"), "desinstalação cancelada avisa");
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(chave, false); Directory.Delete(pasta, true); }
    }

    // Jogo falso, invisível e em tela cheia: o turbo e o modo jogo não podem fechá-lo.
    static void TestarJogoAberto()
    {
        string nome = "otimizador-jogo-" + Process.GetCurrentProcess().Id, exe = Path.Combine(Path.GetTempPath(), nome + ".exe"), lnk = Path.Combine(Sistema.Pasta, "a.lnk");
        File.Copy(Application.ExecutablePath, exe, true);
        var p = Process.Start(new ProcessStartInfo(exe, "--jogo-falso") { UseShellExecute = false });
        try
        {
            for (int i = 0; i < 100 && p.MainWindowHandle == IntPtr.Zero; i++) { Thread.Sleep(100); p.Refresh(); }
            Action<string> atalho = parametros =>
            {
                dynamic a = ((dynamic)Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"))).CreateShortcut(lnk);
                a.TargetPath = exe; a.Arguments = parametros; a.Save();
            };
            Directory.CreateDirectory(Sistema.Pasta);
            Verificar(Sistema.ProgramasAbertos().Any(i => i.Nome == nome && i.Exe.Equals(exe, StringComparison.OrdinalIgnoreCase)), "jogo aberto aparece para escolher");
            atalho("");
            bool semParametros = Sistema.JogoJaAberto(lnk) == nome;
            atalho("-applaunch 1");
            Verificar(Sistema.JogoJaAberto(exe) == nome && semParametros && Sistema.JogoJaAberto(lnk) == null && Sistema.JogoJaAberto(@"C:\outra\" + nome + ".exe") == null, "reconhecer o jogo que já está aberto");
            bool antes = Sistema.JogosEmUso().Contains(nome);
            Sistema.NotarTelaCheia(p.MainWindowHandle);
            var emUso = Sistema.JogosEmUso();
            Verificar(!antes && emUso.Contains(nome) && Sistema.AbertosTurbo().Any(i => i.Nome == nome) && !Sistema.AbertosTurbo(emUso).Any(i => i.Nome == nome), "turbo não fecha o jogo em tela cheia");
        }
        finally { p.Kill(); p.WaitForExit(); for (int i = 0; i < 20 && File.Exists(exe); i++) try { File.Delete(exe); } catch (UnauthorizedAccessException) { Thread.Sleep(100); } }
        Verificar(!Sistema.JogosEmUso().Contains(nome) && Sistema.JogoJaAberto(exe) == null, "jogo fechado deixa de contar");
    }

    static void TestarPartidas()
    {
        string m;
        Func<string, string, bool, bool, string, string> julgar = (arquivo, comando, ferramenta, existe, assinatura) => Sistema.Julgar(arquivo, comando, ferramenta, existe, assinatura, out m);
        const string ps = @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe", aviso = "⚠ Suspeito";
        Verificar(julgar(@"C:\x\a.exe", @"C:\x\a.exe -o stratum+tcp://p:3333", false, true, "Valid") == aviso
            && julgar(ps, ps + " -w hidden -enc SQBFAFgAIAAoAE4AZQB3AC0ATwBiAGoA", true, true, "Valid") == aviso
            && julgar(@"C:\Windows\System32\mshta.exe", "mshta.exe http://a.b/c", true, true, "Valid") == aviso
            && julgar(@"C:\Users\a\AppData\Roaming\svchost.exe", "", false, true, "Valid") == aviso
            && julgar(@"C:\Users\a\AppData\Roaming\x\y.exe", "", false, true, "NotSigned") == aviso
            && julgar(@"C:\Program Files\x\y.exe", "", false, true, "HashMismatch") == aviso, "reconhecer minerador, comando escondido, nome falso e arquivo alterado");
        Verificar(julgar(@"C:\Program Files (x86)\Dropbox\Client\Dropbox.exe", "Dropbox.exe /systemstartup", false, true, "Valid") == "Normal"
            && julgar(@"C:\Windows\System32\subst.exe", @"subst.exe G: ""C:\Users\a\Dropbox\A&B""", true, true, "Valid") == "Normal"
            && julgar(@"C:\Users\a\Desktop\p\p.exe", "", false, true, "NotSigned") == "Conferir" && julgar(@"C:\x\sumiu.exe", "", false, false, "") == "Conferir"
            && julgar(ps, ps + @" -ExecutionPolicy Bypass -File C:\x\a.ps1", true, true, "Valid") == "Conferir", "programa comum não vira suspeito");
        Verificar(Sistema.SepararLinha(@"C:\Program Files\a b\c.exe -x y")[0] == @"C:\Program Files\a b\c.exe" && Sistema.SepararLinha(@"""C:\a b\c.exe"" /s")[1] == "/s"
            && Sistema.ArquivosCitados(@"/c ""C:\a b\x.bat"" & D:\y.ps1").SequenceEqual(new[] { @"C:\a b\x.bat", @"D:\y.ps1" })
            && Sistema.ArquivosCitados("-m:aeinv.dll -f:Atualizar").Single() == "aeinv.dll", "separar programa e arquivos do comando");
        Verificar(Sistema.Aspas("a'; calc ’b") == "'a''; calc ’’b'", "nome com aspas não vira comando");

        // De verdade, com itens criados aqui: desligar, ligar e remover, conferindo a cópia.
        const string run = @"Software\Microsoft\Windows\CurrentVersion\Run", aprovados = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
        string nome = "OtimizadorTeste" + Process.GetCurrentProcess().Id, valor = @"C:\Windows\System32\cmd.exe /c exit";
        Func<List<Item>> meus = () => Sistema.Partidas().Where(i => i.Nome == nome).ToList();
        dynamic agenda = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service"));
        agenda.Connect();
        bool tarefa = false;
        try
        {
            using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(run)) k.SetValue(nome, valor);
            var i = meus().Single();
            Verificar(i.Status == "Ativo" && i.Detalhe.Contains("janela preta") && Sistema.InverterPartidas(new List<Item> { i }) == "" && (i = meus().Single()).Status == "Desativado"
                && Sistema.InverterPartidas(new List<Item> { i }) == "" && (i = meus().Single()).Status == "Ativo", "desligar e ligar o que abre sozinho");
            string r = Sistema.RemoverPartidas(new List<Item> { i });
            var copia = Directory.GetFiles(Path.Combine(Sistema.Pasta, "removidos"), "*.reg").Single();
            Verificar(r.StartsWith("Removidos: 1") && meus().Count == 0, "remover o que abre sozinho");
            Process.Start(new ProcessStartInfo("reg.exe", "import \"" + copia + "\"") { UseShellExecute = false, CreateNoWindow = true }).WaitForExit();
            using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(run)) Verificar((string)k.GetValue(nome) == valor, "a cópia traz o item de volta");

            // Os mesmos comandos do administrador, em uma tarefa do próprio usuário.
            try
            {
                dynamic d = agenda.NewTask(0);
                dynamic a = d.Actions.Create(0);
                a.Path = @"C:\Windows\System32\cmd.exe";
                a.Arguments = "/c exit";
                agenda.GetFolder("\\").RegisterTaskDefinition(nome + "'t", d, 2, null, null, 3, null);
                tarefa = true;
            }
            catch (Exception x) { Console.WriteLine("       tarefa de teste não criada: " + x.Message); }
            if (tarefa)
            {
                Func<Item> ler = () => Sistema.Partidas().SingleOrDefault(x => x.Nome == nome + "'t");
                Action<string> rodar = c => Process.Start(new ProcessStartInfo("powershell.exe", "-NoProfile -NonInteractive -EncodedCommand " + Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(Sistema.MontarAdmin(new[] { c })))) { UseShellExecute = false, CreateNoWindow = true }).WaitForExit();
                var t = ler();
                rodar(t.Desligar);
                bool desligou = ler().Status == "Desativado";
                rodar(t.Ligar);
                bool ligou = ler().Status == "Ativo";
                t.Copiar();
                rodar(t.Remover);
                tarefa = ler() != null;
                Verificar(desligou && ligou && !tarefa && Directory.GetFiles(Path.Combine(Sistema.Pasta, "removidos"), "*.xml").Length == 1, "desligar, ligar e remover tarefa agendada");
            }
        }
        finally
        {
            using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(run, true)) k.DeleteValue(nome, false);
            using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(aprovados, true)) if (k != null) k.DeleteValue(nome, false);
            if (tarefa) agenda.GetFolder("\\").DeleteTask(nome + "'t", 0);
        }
        var relogio = Stopwatch.StartNew();
        Sistema.Partidas();
        var todos = Sistema.PartidasComUso();
        Console.WriteLine("       reler o que abre sozinho: " + relogio.ElapsedMilliseconds + " ms");
        foreach (var i in todos) Console.WriteLine("       " + i.Aviso + " | " + i.Nome + " | " + i.Status + " | " + i.Uso + " | " + i.Detalhe + " | " + i.Extra + (i.Trava == null ? "" : " | trava"));
        Console.WriteLine("       " + Sistema.ResumoPartidas(todos).Replace("\r\n", " "));
        Verificar(todos.Count > 0 && todos.All(i => i.Exame != null && i.Aviso != null), "lista do que abre sozinho");
        Verificar(Sistema.Peso(20 << 20, 0) == "Leve: 20 MB, 0,0%" && Sistema.Peso(150 << 20, 0.2).StartsWith("Médio") && Sistema.Peso(20 << 20, 7).StartsWith("Pesado"), "peso de cada item");
        // O uso mostrado precisa bater com o que o Windows informa.
        var comparar = todos.FirstOrDefault(i => i.Uso.Contains(" MB"));
        if (comparar != null)
        {
            long mb = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(comparar.Exe)).Sum(p => p.WorkingSet64) >> 20, lido = long.Parse(System.Text.RegularExpressions.Regex.Match(comparar.Uso, @"(\d+) MB").Groups[1].Value);
            Verificar(Math.Abs(mb - lido) <= Math.Max(20, mb / 5), "uso bate com o do Windows (" + comparar.Nome + ": " + lido + " e " + mb + " MB)");
        }
        var travado = new Item { Nome = "x", Chave = "x", Trava = "é driver" };
        Verificar(Sistema.RemoverPartidas(new List<Item> { travado }) == "x: é driver", "driver e parte do Windows nunca são removidos");
    }

    [STAThread]
    static void Main(string[] args)
    {
        if (args.Length == 2 && args[0] == "--fps") { Environment.ExitCode = Sistema.ServirFps(int.Parse(args[1])); return; } // aberto pelo painel, como no programa de verdade
        if (args.Length == 1 && args[0] == "--dormir") { new System.Windows.Forms.Form().CreateControl(); Thread.Sleep(30000); return; }
        if (args.Length == 1 && args[0] == "--jogo-falso") { Application.Run(new Form { Text = "Jogo & falso", FormBorderStyle = FormBorderStyle.None, WindowState = FormWindowState.Maximized, Opacity = 0 }); return; }
        // Dados numa pasta própria: um Otimizador aberto não vê os arquivos do teste, e as listas do usuário ficam intactas.
        Sistema.Pasta = Path.Combine(Path.GetTempPath(), "otimizador-dados-" + Process.GetCurrentProcess().Id);
        AppDomain.CurrentDomain.ProcessExit += (s, e) => { if (Directory.Exists(Sistema.Pasta)) Directory.Delete(Sistema.Pasta, true); };
        if (args.Length > 0) { TestarTelas(args); return; }
        var abertos = Sistema.Abertos();
        Verificar(abertos.Count > 0 && !abertos.Any(i => i.Nome == "explorer" || i.Nome == "svchost" || i.Nome == "Teste"), "abertos sem processos do Windows");
        Verificar(Sistema.Inicializacao().Count > 0, "lista de inicialização");
        Verificar(Sistema.Recursos().Any(i => i.Ligar != null), "lista de recursos");
        var apps = Sistema.Apps();
        Verificar(apps.Count > 0 && !apps.Any(i => i.Nome.Contains("WindowsStore")), "apps sem a Loja");
        Verificar(apps[0].Nome == "Microsoft Edge" && apps[1].Nome == "Cortana" && apps[0].Acao != null && apps.Count(i => i.Nome.Contains("MicrosoftEdge") || i.Nome.Contains("549981C3F5F10")) == 0, "Edge e Cortana na lista de desinstalar");
        Console.WriteLine("       Edge: " + apps[0].Status + "; Cortana: " + apps[1].Status);
        if (apps[1].Status == "Não instalado") Verificar(Sistema.Desinstalar(apps[1]).Contains("não está instalado"), "desinstalar o que não existe só avisa");
        Verificar(string.Join("~", Sistema.LinhaDesinstalar("MsiExec.exe /I{A-1}")) == "MsiExec.exe~/X{A-1}"
            && string.Join("~", Sistema.LinhaDesinstalar(@"C:\Program Files\WinRAR\uninstall.exe")) == @"C:\Program Files\WinRAR\uninstall.exe~"
            && string.Join("~", Sistema.LinhaDesinstalar("\"C:\\a b\\u.exe\" /I{A-1} /x")) == @"C:\a b\u.exe~/I{A-1} /x", "linha do desinstalador");
        TestarProgramas();
        TestarJogoAberto();
        // Desinstalador falso, numa pasta criada aqui: confere os parâmetros, o arquivo temporário e a arrumação no fim.
        string edge = Path.Combine(Path.GetTempPath(), "otimizador edge " + Process.GetCurrentProcess().Id);
        Directory.CreateDirectory(edge + "\\apps");
        try
        {
            File.WriteAllText(edge + "\\setup.cmd", "@if exist \"%~dp0apps\\Microsoft.MicrosoftEdge_8wekyb3d8bbwe\\MicrosoftEdge.exe\" echo %*> \"%~dp0rodou.txt\"");
            Ps("Invoke-Expression ([Console]::In.ReadToEnd())", Sistema.MontarAdmin(new[] { Sistema.ComandoEdge(edge + "\\setup.cmd", edge + "\\apps") }));
            string rodou = File.Exists(edge + "\\rodou.txt") ? File.ReadAllText(edge + "\\rodou.txt") : "";
            Verificar(rodou.Contains("--force-uninstall") && !rodou.Contains("delete-profile") && !rodou.Contains("webview") && Directory.GetDirectories(edge + "\\apps").Length == 0, "desinstalador do Edge recebe os parâmetros e não deixa sobra");
        }
        finally { Directory.Delete(edge, true); }
        Console.WriteLine("       desempenho máximo ativo: " + Sistema.DesempenhoMaximoAtivo() + "; " + Sistema.Memoria());
        Verificar(Sistema.PlanoMaximo("GUID: 381b4222-f694-41f0-9685-ff5bb260df2e  (Equilibrado) *\r\nGUID: 0127042a-46df-4348-b387-584338dda504  (Desempenho M\uFFFDximo)") == "0127042a-46df-4348-b387-584338dda504"
            && Sistema.PlanoMaximo("GUID: 8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c  (Alto desempenho)") == null && Sistema.PlanoMaximo("GUID: 0717a1ad-0000-4d45-9e5e-6d6178696d6f  (Maximales)") != null, "achar o plano Desempenho Máximo");

        try
        {
            Sistema.InverterInicio(new Item { Status = "Ativo", Detalhe = "Programa", Chave = Chave, Valor = "p" });
            Verificar(((byte[])Lido("p"))[0] == 3, "desativar programa");
            Sistema.InverterInicio(new Item { Status = "Desativado", Detalhe = "Programa", Chave = Chave, Valor = "p" });
            Verificar(((byte[])Lido("p"))[0] == 2, "reativar programa");
            Sistema.InverterInicio(new Item { Status = "Ativo", Detalhe = "App da Loja", Chave = Chave, Valor = "State" });
            Verificar((int)Lido("State") == 1, "desativar app da Loja");
            Sistema.InverterRecursos(new[] { Sistema.Registro("r", Chave, "r", "", "") }.ToList());
            Verificar((int)Lido("r") == 0, "desativar recurso");
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(Chave, false); }

        // Comandos de administrador: só confere a sintaxe, sem executar.
        var trocas = Sistema.Recursos().Concat(Sistema.PoliticasET()).Concat(Sistema.Risco()).Where(i => i.Ligar != null).ToList();
        var comandos = trocas.SelectMany(i => new[] { i.Ligar, i.Desligar }).Concat(Sistema.Limpeza().Select(i => i.Comando))
            .Concat(new[] { Sistema.ComandoListar(), Sistema.ComandoCriar("d'água"), Sistema.ComandoVoltar(1), Sistema.ComandoExcluir(new[] { 1, 2 }), Sistema.TempUsuario(), Sistema.TempWindows(), Sistema.LogsWindows(), Sistema.ComandoEdge(@"C:\d'água\setup.exe", @"C:\x") }).ToList();
        string roteiro = Sistema.MontarAdmin(comandos);
        Verificar(trocas.Count > 20 && Ps("[void][ScriptBlock]::Create([Console]::In.ReadToEnd())", roteiro) == 0, "sintaxe de " + comandos.Count + " comandos");
        // Limite de uma linha de comando do Windows, com todos os itens marcados de uma vez.
        Verificar(Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(Sistema.MontarAdmin(Sistema.PoliticasET().Select(i => i.Desligar)))).Length < 32000, "tamanho do comando");
        var politicas = Sistema.PoliticasET();
        Verificar(politicas.Count > 28 && politicas.Select(i => i.Nome).Distinct().Count() == politicas.Count && politicas.All(i => i.Detalhe != "" && i.Extra != "" && i.Desligar != ""), politicas.Count + " políticas com ganho e risco");

        // Conferência das políticas, com registro, edição e respostas do Windows simulados.
        Func<string, string, bool, int?, bool?, string> exame = (valor, edicao, gravado, vigor, automatico) =>
        {
            var i = politicas.Single(x => x.Valores.Any(v => v[1] == valor));
            Sistema.Examinar(i, edicao, x => gravado ? (object)int.Parse(x[2]) : null, v => v == valor ? vigor : null, () => automatico);
            return i.Status + "|" + i.Aviso;
        };
        foreach (var i in politicas) Console.WriteLine("       " + i.Nome + ": " + i.Status + " [" + i.Aviso + "]");
        Verificar(politicas.All(i => i.Aviso != "" && i.Exame.Contains(i.Valores[0][1])), "toda política é conferida e mostra o registro");
        Verificar(exame("AllowCloudSearch", "Core", false, 1, null) == "Ativo|⚠ Sem garantia no Home" && exame("AllowCloudSearch", "Professional", false, 1, null) == "Ativo|Compatível", "aviso conforme a edição");
        Verificar(exame("AllowCloudSearch", "Core", true, 0, null).StartsWith("Desativado|✔") && exame("AllowCloudSearch", "Professional", true, 1, null) == "Gravado|⚠ O Windows ainda não leu", "valor em vigor ou ainda não lido");
        Verificar(exame("NoAutoUpdate", "Core", true, null, true).StartsWith("Sem efeito|✖") && exame("NoAutoUpdate", "Professional", true, null, false).StartsWith("Desativado|✔") && exame("NoAutoUpdate", "Core", true, null, null).StartsWith("Gravado|⚠"), "Windows Update ignorou, obedeceu ou não respondeu");
        Verificar(exame("DisableSoftLanding", "Professional", true, null, null).StartsWith("Gravado|⚠ Só vale") && !exame("DisableSoftLanding", "Enterprise", true, null, null).Contains("⚠"), "política só de empresa");
        Verificar(exame("AllowTelemetry", "Core", true, null, null).StartsWith("Reduzido|") && exame("StartupBoostEnabled", "Core", true, null, null) == "Gravado|O Edge lê ao abrir", "telemetria e Edge");
        var metade = politicas.Single(x => x.Nome == "Coleta de dados");
        Sistema.Examinar(metade, "Core", x => x == metade.Valores[0] ? (object)0 : null, v => null, () => null);
        Verificar(metade.Ativo && metade.Aviso.StartsWith("⚠ Só 1 de"), "política gravada pela metade");
        // Dois itens que gravam o mesmo valor bagunçariam o status um do outro.
        Func<Item, string[]> valores = i => System.Text.RegularExpressions.Regex.Matches(i.Desligar ?? "", "GravarPol ('[^']+' '[^']+')").Cast<System.Text.RegularExpressions.Match>().Select(m => m.Groups[1].Value).ToArray();
        var gravados = Sistema.Recursos().Concat(politicas).SelectMany(valores).ToList();
        Verificar(gravados.Count > 40 && gravados.Distinct(StringComparer.OrdinalIgnoreCase).Count() == gravados.Count, "nenhuma política repetida entre as abas");
        foreach (var n in new[] { "Hibernação", "Indexação da pesquisa", "Integridade de memória" })
            Console.WriteLine("       " + n + ": " + trocas.Single(i => i.Nome == n).Status);
        var turbo = Sistema.ServicosTurbo();
        Console.WriteLine("       turbo pararia: " + string.Join(", ", turbo));
        // Nada de rede, áudio, segurança ou acesso remoto, nem arrastado por dependência.
        Verificar(turbo.All(n => Sistema.Dispensaveis.Contains(n, StringComparer.OrdinalIgnoreCase)), "turbo só para serviços da lista");
        var turboJogo = Sistema.ServicosTurbo(true);
        Console.WriteLine("       modo jogo pararia também: " + string.Join(", ", turboJogo.Except(turbo)));
        Verificar(turbo.All(turboJogo.Contains) && turboJogo.Except(turbo).All(Sistema.DispensaveisJogo.Contains), "modo jogo só para serviços da lista");
        // Serviços de áudio, Bluetooth, USB, Wi-Fi e cabo, e tudo de que eles dependem.
        var essenciais = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Action<System.ServiceProcess.ServiceController> juntar = null;
        juntar = x => { if (essenciais.Add(x.ServiceName)) foreach (var d in x.ServicesDependedOn) juntar(d); };
        var nomesEssenciais = new[] { "Audiosrv", "AudioEndpointBuilder", "bthserv", "BTAGService", "BthAvctpSvc", "BluetoothUserService", "DeviceAssociationService", "DevicesFlowUserSvc", "hidserv", "PlugPlay",
            "WlanSvc", "dot3svc", "NlaSvc", "netprofm", "nsi", "Dhcp", "Dnscache", "Wcmsvc", "RmSvc", "LanmanWorkstation", "iphlpsvc", "WinHttpAutoProxySvc", "RasMan", "SSDPSRV", "wcncsvc", "StiSvc", "PhoneSvc", "lfsvc" };
        foreach (var x in System.ServiceProcess.ServiceController.GetServices().Where(x => nomesEssenciais.Contains(x.ServiceName.Split('_')[0]))) juntar(x);
        Verificar(essenciais.Count > 20 && !Sistema.Dispensaveis.Concat(Sistema.DispensaveisJogo).Any(essenciais.Contains), "turbo não para áudio, Bluetooth, USB nem internet");
        Verificar(new[] { "FxSound", "RAVCpl64", "RtkAudUService64", "lghub_agent", "SteelSeriesGG", "openvpn-gui" }.All(Sistema.Conexao)
            && !new[] { "brave", "claude", "Dropbox", "EXCEL", "ms-teams", "steam", "copilotapp", "msedge", "node", "OneDrive", "web-agent" }.Any(Sistema.Conexao), "reconhecer programas de áudio e rede");
        Verificar(new[] { "SynTPEnh", "ETDCtrl", "nvda", "DS4Windows", "avastui", "egui", "FxSound" }.All(Sistema.Essencial)
            && !new[] { "brave", "claude", "NVIDIA App", "steam", "preset", "javaw", "Teams", "web-agent" }.Any(Sistema.Essencial), "nunca fechar touchpad, controle, leitor de tela e antivírus");
        Verificar(Sistema.Duracao(new TimeSpan(0, 3, 7, 59)) == "03:07:59" && Sistema.Duracao(new TimeSpan(1, 2, 5, 0)) == "26:05:00" && Sistema.Duracao(new TimeSpan(7, 0, 0, 0)) == "168:00:00", "tempo ligado em hh:mm:ss");
        TestarPartidas();
        var geral = Sistema.VisaoGeral();
        foreach (var i in geral) Console.WriteLine("       " + i.Nome + ": " + i.Status + " [" + i.Detalhe + "]");
        Verificar(geral.Count > 12 && !geral.Any(i => i.Status == "O Windows não informou") && geral.All(i => i.Detalhe != "Pode melhorar" || i.Extra != ""), "visão geral completa e com dicas");
        // Outros Windows, simulados pelo número da versão.
        Verificar(Sistema.NomeWindows(26300, "Professional", "26H2") == "Windows 11 Pro 26H2" && Sistema.NomeWindows(19045, "CoreSingleLanguage", "22H2") == "Windows 10 Home 22H2", "reconhecer versão e edição");
        Verificar(Sistema.Compativel(19045, "Client") && Sistema.Compativel(17763, "Client") && Sistema.Compativel(22000, "Client")
            && !Sistema.Compativel(7601, "Client") && !Sistema.Compativel(9600, "Client") && !Sistema.Compativel(14393, "Client") && !Sistema.Compativel(26100, "Server") && !Sistema.Compativel(0, ""), "recusar Windows antigo e Server");
        var porVersao = Sistema.Politica("x", "", "", "sub|sempre|1", "sub|futura|1|" + (Sistema.Build + 1), "sub|atual|1|" + Sistema.Build);
        Verificar(porVersao.Desligar.Contains("sempre") && porVersao.Desligar.Contains("atual") && !porVersao.Desligar.Contains("futura") && !porVersao.Ligar.Contains("futura"), "pular política que não existe neste Windows");
        Console.WriteLine("       este PC: " + Sistema.EsteWindows + ", compatível: " + Sistema.EsteCompativel);
        Verificar(Sistema.VoltarPonto(Sistema.Pontos().Take(0).ToList()).StartsWith("Marque"), "voltar exige um ponto marcado");
        Verificar(Sistema.Pontos().Single().Nome.Contains("ainda não") && Sistema.ExcluirPontos(Sistema.Pontos()).StartsWith("Marque"), "sem leitura, avisa e não exclui nada");
        Sistema.SalvarLinhas("pontos.txt", new string[0]);
        Verificar(Sistema.Pontos().Single().Nome.Contains("não tem"), "PC sem pontos");
        Sistema.SalvarLinhas("pontos.txt", new[] { "17|29/12/2026 11:05|Otimizador | teste", "16|28/12/2026 11:44|Agendado" });
        Verificar(Sistema.Pontos().Count == 2 && Sistema.Pontos()[0].Status == "17" && Sistema.Pontos()[0].Nome == "Otimizador | teste", "ler a lista de pontos");
        File.Delete(Path.Combine(Sistema.Pasta, "pontos.txt"));
        // Pontos de mentira: a função do Windows e a lista são trocadas por outras, e só os marcados podem sair.
        const string falsos = "\n$script:p=@(15,16,17); function Get-ComputerRestorePoint { $script:p | ForEach-Object { [pscustomobject]@{SequenceNumber=$_} } }\nfunction ApagarPonto($n){ if($n -ne 99){ $script:p=@($script:p | Where-Object { $_ -ne $n }) } }\n";
        string soFuncoes = Sistema.ComandoExcluir(new int[0]).Replace("ExcluirPontos @()", "");
        Func<string, int> simular = passo => Ps("Invoke-Expression ([Console]::In.ReadToEnd())", "$ErrorActionPreference='Stop'\n" + soFuncoes + falsos + passo);
        Verificar(simular("ExcluirPontos @(15,17); if(($script:p -join ',') -ne '16'){ exit 5 }") == 0, "excluir só os pontos marcados");
        Verificar(simular("$script:p+=99; $e=0; try { ExcluirPontos @(99) } catch { $e=7 }; exit $e") == 7, "ponto que o Windows não excluiu vira aviso");
        // Número que não existe, sem administrador: só confere que a função do Windows é encontrada e recusa.
        Verificar(Ps("Invoke-Expression ([Console]::In.ReadToEnd())", soFuncoes + "\nif((ApagarPonto 987654321) -ne 0){ exit 3 }") == 3, "função do Windows para excluir ponto");

        // Mesmas funções, apontadas para a chave de teste do usuário.
        var politica = Sistema.Politica("x", "", "", "sub|v|7");
        string funcoes = Sistema.Funcoes.Replace(@"HKLM:\", @"HKCU:\" + Chave + @"\");
        try
        {
            Ps("Invoke-Expression ([Console]::In.ReadToEnd())", funcoes + politica.Desligar);
            using (var k = Registry.CurrentUser.OpenSubKey(Chave + @"\sub")) Verificar(k != null && 7.Equals(k.GetValue("v")), "gravar política");
            Ps("Invoke-Expression ([Console]::In.ReadToEnd())", funcoes + politica.Ligar);
            using (var k = Registry.CurrentUser.OpenSubKey(Chave + @"\sub")) Verificar(k != null && k.GetValue("v") == null, "remover política");
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(Chave, false); }

        // Limpeza numa pasta criada aqui, com um atalho de pasta apontando para fora dela.
        string raiz = Path.Combine(Path.GetTempPath(), "otimizador-limpeza-" + Process.GetCurrentProcess().Id), alvo = raiz + "\\alvo", fora = raiz + "\\fora";
        Directory.CreateDirectory(alvo + "\\sub"); Directory.CreateDirectory(fora);
        foreach (var f in new[] { alvo + "\\a.tmp", alvo + "\\sub\\b.tmp", alvo + "\\leitura.tmp", alvo + "\\aberto.tmp", fora + "\\intacto.txt" }) File.WriteAllText(f, "x");
        File.SetAttributes(alvo + "\\leitura.tmp", FileAttributes.ReadOnly);
        try
        {
            Ps("New-Item -ItemType Junction -Path '" + alvo + "\\atalho' -Target '" + fora + "' | Out-Null", "");
            // Aberto do jeito mais permissivo, em que o Windows deixaria apagar.
            using (new FileStream(alvo + "\\aberto.tmp", FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                Ps("Invoke-Expression ([Console]::In.ReadToEnd())", Sistema.Funcoes + "LimparPasta '" + alvo + "'");
            Verificar(File.Exists(alvo + "\\aberto.tmp"), "limpeza mantém arquivo aberto");
            Verificar(Directory.GetFiles(alvo).Length == 1 && !Directory.Exists(alvo + "\\sub"), "limpeza apaga todo o resto");
            Verificar(Directory.Exists(alvo + "\\atalho") && File.Exists(fora + "\\intacto.txt"), "limpeza não segue atalho");
        }
        finally { if (Directory.Exists(alvo + "\\atalho")) Directory.Delete(alvo + "\\atalho"); Directory.Delete(raiz, true); }

        Verificar(Sistema.ComandoOrfao("\"C:\\nao existe\\a.exe\" /x") && Sistema.ComandoOrfao(@"C:\nao existe\a.exe /x")
            && !Sistema.ComandoOrfao(@"%windir%\explorer.exe /x") && !Sistema.ComandoOrfao(@"\\servidor\a.exe") && !Sistema.ComandoOrfao("a.exe") && !Sistema.ComandoOrfao(null), "programa inexistente");

        // Vigia: reabre quando a janela é encerrada, para quando o modo jogo acaba e desiste se ela cair sem parar.
        Func<string, Process> falsa = n => Process.Start(new ProcessStartInfo("ping.exe", "-n " + n + " 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true });
        int reaberturas = 0, desistiu = 0;
        Process primeira = falsa("60"), segunda = null;
        var vigia = System.Threading.Tasks.Task.Run(() => Sistema.Vigiar(primeira, () => reaberturas == 0 || segunda == null, () => { reaberturas++; return segunda = falsa("60"); }, () => desistiu++));
        Thread.Sleep(300);
        Verificar(reaberturas == 0, "vigia não reabre com a janela aberta");
        primeira.Kill();
        Verificar(vigia.Wait(5000) && reaberturas == 1 && desistiu == 0 && !segunda.HasExited, "vigia reabre e termina com o modo jogo");
        segunda.Kill();
        reaberturas = 0;
        Sistema.Vigiar(null, () => true, () => { reaberturas++; var p = falsa("60"); p.Kill(); return p; }, () => desistiu++);
        Verificar(reaberturas == 4 && desistiu == 1, "vigia desiste se a janela cair sem parar");

        Sistema.Vigiar(null, () => true, () => { throw new FileNotFoundException(); }, () => desistiu++);
        Verificar(desistiu == 2, "vigia devolve a tela se o .exe sumir");

        Verificar(new[] { @"C:\Users\a\AppData\Local\Temp\", @"C:\Temp", @"C:\Users\a\AppData\Local\Temp\2\", @"D:\tmp\" }.All(Sistema.PastaTemporaria)
            && !new[] { @"C:\Users\a\", @"C:\Windows\", @"C:\", @"C:\Users\temporario\", "" }.Any(Sistema.PastaTemporaria) && Sistema.TempUsuario().Contains("Temp"), "nunca esvaziar pasta que não é temporária");
        if (!Sistema.TurboLigado)
        {
            string marca = Path.Combine(Sistema.Pasta, "turbo.txt");
            Sistema.SalvarLinhas("turbo.txt", new string[0]);
            bool atual = Sistema.TurboAtual;
            File.SetLastWriteTime(marca, DateTime.Now.AddYears(-1));
            Verificar(atual && Sistema.TurboLigado && !Sistema.TurboAtual, "perceber que o PC reiniciou com o turbo ligado");
            // Serviço que já fica parado normalmente: depois de reiniciar, desligar o turbo não pode pedir administrador para ligá-lo.
            string parado = System.ServiceProcess.ServiceController.GetServices().First(s => s.Status == System.ServiceProcess.ServiceControllerStatus.Stopped && s.StartType == System.ServiceProcess.ServiceStartMode.Manual).ServiceName;
            Sistema.SalvarLinhas("turbo.txt", new[] { "", "Desativado", parado });
            File.SetLastWriteTime(marca, DateTime.Now.AddYears(-1));
            var desligar = System.Threading.Tasks.Task.Run((Func<string>)Sistema.DesligarTurbo);
            Verificar(desligar.Wait(10000) && !Sistema.TurboLigado, "desligar o turbo depois de reiniciar não religa serviço à toa");
            File.Delete(marca);
        }

        // Prioridade: só mexe em processos criados aqui, e só se o modo jogo não estiver em uso.
        if (!Sistema.ModoJogo && Sistema.LerLinhas("prioridades.txt").Length == 0)
        {
            // Com janela, como um jogo: sem ela o Windows não registra prioridade de vídeo.
            Func<Process> comJanela = () => Process.Start(new ProcessStartInfo(System.Reflection.Assembly.GetExecutingAssembly().Location, "--dormir") { UseShellExecute = false, CreateNoWindow = true });
            Process alto = comJanela(), baixo = comJanela();
            Thread.Sleep(1500);
            Func<Process, int[]> estado = p => { int v, m = 0; D3DKMTGetProcessSchedulingPriorityClass(p.Handle, out v); GetProcessInformation(p.Handle, 0, ref m, 4); p.Refresh(); return new[] { (int)p.PriorityClass, v, m }; };
            var antes = estado(baixo);
            bool aceitou = Sistema.Priorizar(alto, "jogo") && Sistema.Priorizar(baixo, "outro") && Sistema.Priorizar(baixo, "jogo");
            int[] a = estado(alto), b = estado(baixo);
            Console.WriteLine("       CPU/vídeo/RAM: normal " + string.Join("/", antes) + ", jogo " + string.Join("/", a) + ", outro " + string.Join("/", b));
            Verificar(aceitou && a[0] == (int)ProcessPriorityClass.High && a[1] > antes[1] && b[0] == (int)ProcessPriorityClass.BelowNormal && b[1] < antes[1] && b[2] < antes[2], "jogo sobe e os outros descem");
            Verificar(Sistema.ResumoPrioridade().Contains(alto.ProcessName), "resumo cita o jogo");
            Func<Process, bool> economico = p => { var e = new[] { 1, 0, 0 }; return GetProcessInformation(p.Handle, 4, e, 12) && (e[1] & e[2] & 1) == 1; };
            bool ecoCerto = economico(baixo) && !economico(alto);
            Sistema.RestaurarPrioridades();
            Verificar(estado(alto).SequenceEqual(antes) && estado(baixo).SequenceEqual(antes) && Sistema.LerLinhas("prioridades.txt").Length == 0, "prioridades voltam ao original");
            Verificar(ecoCerto && !economico(baixo), "os outros ficam no modo econômico, e só durante o jogo");
            alto.Kill(); baixo.Kill();
        }

        // Exceção: o auxiliar aberto pelo aplicativo mantido fica; outro com o mesmo nome fecha.
        string sufixo = Process.GetCurrentProcess().Id.ToString(), pai = "otimizador-pai-" + sufixo, aux = "otimizador-aux-" + sufixo, tmp = Path.GetTempPath();
        File.Copy(Path.Combine(Environment.SystemDirectory, "cmd.exe"), tmp + pai + ".exe"); File.Copy(Path.Combine(Environment.SystemDirectory, "PING.EXE"), tmp + aux + ".exe");
        try
        {
            Process.Start(new ProcessStartInfo(tmp + pai + ".exe", "/c \"" + tmp + aux + ".exe\" -n 60 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true });
            Thread.Sleep(700);
            var filho = Process.GetProcessesByName(aux);
            Process.Start(new ProcessStartInfo(tmp + aux + ".exe", "-n 60 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true });
            Thread.Sleep(300);
            bool dois = filho.Length == 1 && Process.GetProcessesByName(aux).Length == 2;
            var porPai = Process.GetProcessesByName(aux).Select(p => Sistema.AbertoPorOutro(p.Id)).ToList();
            Verificar(porPai.Contains(true) && !Process.GetProcessesByName("svchost").Any(p => Sistema.AbertoPorOutro(p.Id)), "percebe quando foi aberto por um programa que o turbo fecha");
            string erro = Sistema.Fechar(aux, true, Sistema.ComAuxiliares(new[] { pai }));
            var restou = Process.GetProcessesByName(aux);
            Verificar(dois && erro == null && restou.Length == 1 && restou[0].Id == filho[0].Id, "exceção mantém o aplicativo e o auxiliar dele");
        }
        finally
        {
            foreach (var p in Process.GetProcessesByName(pai).Concat(Process.GetProcessesByName(aux))) try { p.Kill(); p.WaitForExit(); } catch (InvalidOperationException) { }
            File.Delete(tmp + pai + ".exe"); File.Delete(tmp + aux + ".exe");
        }
        // O que volta: fecha o que estava na lista; fica o que não estava, a exceção, o jogo e o que foi aberto por um programa novo.
        string volta = "otimizador-volta-" + sufixo, novo = "otimizador-novo-" + sufixo, ping = Path.Combine(Environment.SystemDirectory, "PING.EXE");
        File.Copy(ping, tmp + volta + ".exe"); File.Copy(Path.Combine(Environment.SystemDirectory, "cmd.exe"), tmp + novo + ".exe");
        try
        {
            // Aberto por um cmd que sai logo, como faz uma tarefa: sem isso, o "pai" seria este teste.
            Func<Process> reabrir = () =>
            {
                var antes = Process.GetProcessesByName(volta).Select(p => p.Id).ToList();
                Process.Start(new ProcessStartInfo("cmd.exe", "/c start \"\" /b \"" + tmp + volta + ".exe\" -n 60 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true }).WaitForExit();
                Thread.Sleep(300);
                return Process.GetProcessesByName(volta).Single(p => !antes.Contains(p.Id));
            };
            Sistema.SalvarLinhas("fechados.txt", new[] { volta });
            var solto = reabrir();
            Process.Start(new ProcessStartInfo(tmp + novo + ".exe", "/c \"" + tmp + volta + ".exe\" -n 60 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true });
            Thread.Sleep(500);
            Verificar(Process.GetProcessesByName(volta).Length == 2 && Sistema.Reabertos().SequenceEqual(new[] { solto.Id }), "só fecha o que estava aberto; o aberto por programa novo fica");
            Sistema.SalvarLinhas("excecoes.txt", new[] { volta });
            bool excecao = Sistema.Reabertos().Count == 0;
            File.Delete(Path.Combine(Sistema.Pasta, "excecoes.txt"));
            Sistema.SalvarLinhas("jogos.txt", new[] { tmp + volta + ".exe||" });
            bool doJogo = Sistema.Reabertos().Count == 0;
            string lnk = tmp + "otimizador-atalho-" + sufixo + ".lnk";
            dynamic a = ((dynamic)Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"))).CreateShortcut(lnk);
            a.TargetPath = ping; a.Arguments = "--processStart " + volta + ".exe"; a.Save();
            Sistema.SalvarLinhas("jogos.txt", new[] { lnk });
            bool doAtalho = Sistema.Reabertos().Count == 0;
            File.Delete(lnk); File.Delete(Path.Combine(Sistema.Pasta, "jogos.txt"));
            Verificar(excecao && doJogo && doAtalho, "exceção, jogo e atalho do jogo não são fechados");
            Sistema.FecharReabertos();
            Verificar(solto.HasExited && Process.GetProcessesByName(volta).Length == 1, "o que voltou é fechado de novo");
            Sistema.SalvarLinhas("fechados.txt", new[] { "outro" });
            var fica = reabrir();
            Sistema.FecharReabertos();
            Verificar(!fica.HasExited, "programa que não estava na lista não é fechado");
            var hora = DateTime.Now;
            Verificar(Enumerable.Range(0, 5).All(i => !Sistema.Insiste("x", hora.AddSeconds(i * 10))) && Sistema.Insiste("x", hora.AddSeconds(50)) && !Sistema.Insiste("x", hora.AddSeconds(200)), "desiste de quem volta sem parar");
        }
        finally
        {
            foreach (var p in Process.GetProcessesByName(novo).Concat(Process.GetProcessesByName(volta))) try { p.Kill(); p.WaitForExit(); } catch (InvalidOperationException) { }
            File.Delete(tmp + volta + ".exe"); File.Delete(tmp + novo + ".exe"); File.Delete(Path.Combine(Sistema.Pasta, "fechados.txt"));
        }
        // Guarda dos serviços: ignora o que não é da lista fixa e sai sozinha quando o turbo desliga.
        Verificar(Sistema.Permitidos(new[] { "WSearch", "WinDefend", "Audiosrv", "wuauserv" }).SequenceEqual(new[] { "WSearch", "wuauserv" }), "guarda recusa serviço fora da lista");
        if (!Sistema.GuardaAtiva)
        {
            Sistema.SalvarLinhas("turbo.txt", new[] { "", "Desativado", "WinDefend" });
            var guarda = System.Threading.Tasks.Task.Run(() => Sistema.GuardarServicos(Sistema.Pasta));
            Thread.Sleep(1500);
            bool ativa = Sistema.GuardaAtiva;
            var saida = System.Threading.Tasks.Task.Run((Func<string>)Sistema.DesligarTurbo);
            Verificar(ativa && saida.Wait(15000) && guarda.Wait(5000) && !Sistema.GuardaAtiva && !Sistema.TurboLigado, "encerrar o turbo usa a guarda, sem pedir administrador");
        }
        string lista = "teste-" + sufixo + ".txt";
        Sistema.SalvarLinhas(lista, new[] { @"C:\Jogos\Ação\jogo.exe", "b" });
        Verificar(Sistema.LerLinhas(lista).SequenceEqual(new[] { @"C:\Jogos\Ação\jogo.exe", "b" }) && Sistema.LerLinhas("nao-existe").Length == 0, "salvar e ler listas");
        File.Delete(Path.Combine(Sistema.Pasta, lista));

        // Arquivo preso por um instante (antivírus, guarda dos serviços): espera em vez de falhar.
        Sistema.SalvarLinhas("turbo.txt", new[] { "", "Desativado" });
        var preso = File.Open(Path.Combine(Sistema.Pasta, "turbo.txt"), FileMode.Open, FileAccess.Read, FileShare.Read);
        var soltar = new System.Threading.Timer(x => preso.Dispose(), null, 500, Timeout.Infinite);
        bool semErro = true;
        try { Sistema.SalvarLinhas("turbo.txt", new[] { "", "Desativado", "x" }); preso = File.Open(Path.Combine(Sistema.Pasta, "turbo.txt"), FileMode.Open, FileAccess.Read, FileShare.Read); soltar.Change(500, Timeout.Infinite); Sistema.DesligarTurbo(); } catch (IOException) { semErro = false; }
        soltar.Dispose(); preso.Dispose();
        Verificar(semErro && !Sistema.TurboLigado, "arquivo preso por um instante não impede ligar nem encerrar");

        // Jogos recentes: lista vazia, ordem, repetido com outra caixa, limite de cinco, linha em branco e remoção.
        Verificar(Sistema.Jogos().Count == 0, "sem jogos salvos");
        for (int i = 1; i <= 7; i++) Sistema.LembrarJogo(@"C:\Jogos\j" + i + ".exe");
        Verificar(string.Join(",", Sistema.Jogos().Select(Path.GetFileNameWithoutExtension)) == "j7,j6,j5,j4,j3", "cinco jogos mais recentes");
        Sistema.LembrarJogo(@"c:\jogos\J4.EXE");
        Verificar(string.Join(",", Sistema.Jogos().Select(Path.GetFileNameWithoutExtension)) == "J4,j7,j6,j5,j3", "jogo repetido sobe para o topo sem duplicar");
        Sistema.EsquecerJogo(@"C:\Jogos\j7.exe");
        Verificar(Sistema.Jogos().Count == 4 && !Sistema.Jogos().Any(x => x.Contains("j7")), "remover jogo da lista");
        Sistema.SalvarLinhas("jogos.txt", new[] { "", @"C:\a.exe", " ", @"C:\A.exe", @"C:\b.lnk" });
        Verificar(Sistema.Jogos().Count == 2, "lista antiga com linhas vazias e repetidas");

        // Cópia com nome único, para nunca fechar um processo do usuário.
        string nome = "otimizador-teste-" + Process.GetCurrentProcess().Id, exe = Path.Combine(Path.GetTempPath(), nome + ".exe");
        File.Copy(Path.Combine(Environment.SystemDirectory, "PING.EXE"), exe);
        try
        {
            Process.Start(new ProcessStartInfo(exe, "-n 60 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true });
            Thread.Sleep(500);
            Verificar(Process.GetProcessesByName(nome).Length == 1 && Sistema.Fechar(nome) == null && Process.GetProcessesByName(nome).Length == 0, "fechar processo");
        }
        finally { File.Delete(exe); }

    }

    // Com uma pasta como argumento, testa só as telas e salva uma imagem de cada uma. Pode rodar ao mesmo tempo que o resto.
    static void TestarTelas(string[] args)
    {
        Directory.CreateDirectory(args[0]);
        Application.EnableVisualStyles();
        // Como no programa aberto: sem isto, cada tela seria preenchida de fora da janela, bem mais devagar.
        System.Windows.Forms.WindowsFormsSynchronizationContext.AutoInstall = false;
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        var j = new Janela { LerPontosAoAbrir = false };
        // Menu do botão: vazio, cheio, com "&" no nome e com arquivo que sumiu.
        Sistema.SalvarLinhas("jogos.txt", new string[0]);
        var jogosCaixa = (ComboBox)Achar(j, "Jogo ou app");
        var resCaixa = (ComboBox)Achar(j, "Resolução no jogo");
        j.MostrarJogos();
        Verificar(jogosCaixa.Items.Count == 1 && jogosCaixa.SelectedIndex == -1 && !resCaixa.Enabled, "sem jogos, a lista só tem Adicionar");
        string real = Path.Combine(Sistema.Pasta, "Ratchet & Clank.exe");
        File.WriteAllText(real, "");
        Sistema.SalvarLinhas("jogos.txt", new[] { real }.Concat(Enumerable.Range(1, 6).Select(i => @"C:\nao existe\j" + i + ".lnk")));
        j.MostrarJogos();
        Verificar(jogosCaixa.Items.Count == 6 && jogosCaixa.Text == "Ratchet & Clank" && jogosCaixa.Items[1].ToString() == "j1 (não encontrado)" && resCaixa.SelectedIndex == 0, "lista com cinco jogos e adicionar");
        var cheiaCaixa = resCaixa.Parent.Controls.OfType<CheckBox>().Single();
        resCaixa.SelectedIndex = resCaixa.Items.Count - 1;
        string menor = resCaixa.Text;
        jogosCaixa.SelectedIndex = 1;
        bool outroLimpo = resCaixa.SelectedIndex == 0 && !cheiaCaixa.Checked;
        jogosCaixa.SelectedIndex = 0;
        Verificar(outroLimpo && resCaixa.Text == menor && cheiaCaixa.Checked && Sistema.TelaDoJogo(real) == menor + "|cheia", "cada jogo lembra a própria resolução e tela cheia");
        jogosCaixa.SelectedIndex = 1;
        resCaixa.Parent.Controls.OfType<Button>().Single().PerformClick();
        if (Sistema.Jogos().Count == 5) Sistema.EsquecerJogo(@"C:\nao existe\j1.lnk"); // PerformClick não age com a janela escondida
        j.MostrarJogos();
        Verificar(jogosCaixa.Items.Count == 5 && jogosCaixa.Items[1].ToString().StartsWith("j2") && resCaixa.Text == menor, "tirar da lista não perde a escolha dos outros");
        // Tela cheia em uma janela comum, e a volta. Só pergunta ao Windows se aceita as resoluções: trocar de verdade piscaria a tela.
        var resolucoes = Sistema.Resolucoes();
        Console.WriteLine("       resoluções: " + string.Join("; ", resolucoes));
        Verificar(resolucoes.Count > 0 && resolucoes.All(x => Sistema.MudarResolucao(x, true) == null) && Sistema.MudarResolucao("123 x 45, 6 Hz", true) != null, "o Windows aceita todas as resoluções da lista");
        using (var falso1 = new Form { StartPosition = FormStartPosition.Manual, Bounds = new Rectangle(100, 100, 800, 600) })
        {
            falso1.Show();
            var cheiaArea = Screen.PrimaryScreen.Bounds;
            bool antesCheia = Sistema.Encheu(falso1.Handle, cheiaArea);
            Sistema.Encher(falso1.Handle, cheiaArea);
            Application.DoEvents();
            bool depoisCheia = Sistema.Encheu(falso1.Handle, cheiaArea);
            Sistema.DevolverJanelas();
            Application.DoEvents();
            Verificar(!antesCheia && depoisCheia && falso1.Bounds == new Rectangle(100, 100, 800, 600), "janela vai para a tela cheia e volta ao tamanho de antes");
        }
        var abas = j.Controls.OfType<TabControl>().Single();
        var paginas = abas.TabPages.Cast<TabPage>().ToList();
        Func<TabPage, bool> livre = p => ((Pagina)p.Tag).Lista.Enabled;
        int redesenhos = 0;
        j.Invalidated += (s, e) => redesenhos++;
        Func<bool> piscou = () => { Application.DoEvents(); redesenhos = 0; for (int i = 0; i < 3; i++) { j.MostrarModoJogo(); Application.DoEvents(); } return redesenhos > 0; };
        var controles = abas.TabPages[1].Controls.OfType<FlowLayoutPanel>().Single(x => x.Dock == DockStyle.Top);
        var caixa = controles.Controls.OfType<CheckBox>().Single(x => x.Text == "Modo jogo");
        Action<string> foto = f => { using (var b = new Bitmap(j.Width, j.Height)) { j.Update(); using (var g = Graphics.FromImage(b)) { var h = g.GetHdc(); PrintWindow(j.Handle, h, 2); g.ReleaseHdc(h); } b.Save(Path.Combine(args[0], f)); } };
        // Sair do jogo desliga o turbo. Sem serviço nem plano salvo, nada muda no Windows; a área de trabalho já está aberta.
        if (Sistema.AreaDeTrabalhoAberta)
        {
            Func<string> sair = () => { var t = j.SairDoJogo(); while (!t.IsCompleted) { Application.DoEvents(); Thread.Sleep(20); } return t.Result; };
            Action ligar = () => { Sistema.SalvarLinhas("modojogo.txt", new[] { "teste" }); Sistema.SalvarLinhas("turbo.txt", new[] { "", "Desativado" }); };
            ligar();
            string fim1 = sair();
            Verificar(!Sistema.ModoJogo && !Sistema.TurboLigado && fim1.Contains("Modo Turbo encerrado"), "sair do jogo desliga o turbo");
            ligar();
            using (File.Open(Path.Combine(Sistema.Pasta, "turbo.txt"), FileMode.Open, FileAccess.Read, FileShare.Read)) fim1 = sair();
            Verificar(!Sistema.ModoJogo && Sistema.TurboLigado && fim1.StartsWith("Área de trabalho de volta") && fim1.Contains("CONTINUA LIGADO"), "falha ao desligar o turbo é avisada");
            fim1 = sair();
            Verificar(Sistema.TurboLigado && !fim1.ToLower().Contains("turbo"), "sem modo jogo, o turbo comum fica como está");
            File.Delete(Path.Combine(Sistema.Pasta, "turbo.txt"));
        }
        // Janela reaberta no modo jogo, sem parar o Windows Explorer e sem processar o relógio que abre o vigia.
        if (!Sistema.ModoJogo)
        {
            Sistema.SalvarLinhas("modojogo.txt", new[] { "teste" });
            try
            {
                j.MostrarModoJogo();
                j.Show();
                var tela = j.Controls.OfType<TableLayoutPanel>().Single();
                var botao = tela.Controls[0];
                Verificar(tela.Visible && tela.Controls.Count == 1 && !abas.Visible && Math.Abs(botao.Left + botao.Width / 2 - tela.Width / 2) <= 2 && Math.Abs(botao.Top + botao.Height / 2 - tela.Height / 2) <= 2, "modo jogo mostra só o botão, centralizado");
                Verificar(paginas.All(livre), "nenhuma aba é lida durante o jogo");
                Verificar(!piscou(), "modo jogo não pisca");
                foto("tela-jogo.png");
            }
            finally { Sistema.EncerrarModoJogo(); }
            j.MostrarModoJogo();
            Verificar(abas.Visible && caixa.Enabled, "janela normal volta depois do modo jogo");
        }
        else j.Show();
        Verificar(!livre(paginas[0]) && paginas.Skip(1).All(livre), "só a aba visível é lida ao abrir");
        Verificar(!piscou(), "janela normal não pisca");
        foreach (var p in paginas)
        {
            // A tela aparece ainda antes de a leitura responder; leituras rápidas terminam dentro do DoEvents.
            var pag = (Pagina)p.Tag;
            bool cobriu = pag.Espera.Visible;
            pag.Espera.VisibleChanged += (s, e) => cobriu |= pag.Espera.Visible && pag.TextoEspera.Text.StartsWith("Carregando");
            abas.SelectedTab = p;
            Application.DoEvents();
            Verificar(cobriu, "tela de carregando na aba " + p.Text);
            if (pag.Espera.Visible) { Thread.Sleep(60); Application.DoEvents(); }
            if (pag.Espera.Visible) foto("carregando" + paginas.IndexOf(p) + ".png");
        }
        abas.SelectedIndex = 0;
        var fim = DateTime.Now.AddSeconds(40);
        while (DateTime.Now < fim && paginas.Any(p => !livre(p))) { Application.DoEvents(); Thread.Sleep(50); }
        using (var este = Process.GetCurrentProcess()) Verificar(string.Equals(Sistema.Caminho(este), este.MainModule.FileName, StringComparison.OrdinalIgnoreCase), "caminho do programa");
        Verificar(Process.GetProcessesByName("avp").Concat(Process.GetProcessesByName("avpui")).Concat(Process.GetProcessesByName("MsMpEng")).All(p => Sistema.Caminho(p) == null), "antivírus fica fora da lista de fechar");
        var muitas = Enumerable.Range(1, 33).Select(i => "item " + i).ToList();
        Verificar(Janela.Resumir(muitas).Split('\n').Length < 16 && Janela.Resumir(muitas).Contains("mais 21") && Janela.Resumir(muitas.Take(12).ToList()).EndsWith("item 12"), "confirmação com muitos itens cabe na tela");
        var area = Screen.PrimaryScreen.WorkingArea;
        Verificar(j.Width <= area.Width && j.Height <= area.Height, "janela cabe na tela");
        // Jogo que não abre: arquivo e atalho quebrados de verdade; o turbo é só o arquivo que diz "ligado", nada é parado nem fechado.
        string semJogo = Path.Combine(Sistema.Pasta, "jogo quebrado.exe"), semAlvo = Path.Combine(Sistema.Pasta, "atalho quebrado.lnk");
        File.WriteAllText(semJogo, "isto não é um programa");
        dynamic atalho = ((dynamic)Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"))).CreateShortcut(semAlvo);
        atalho.TargetPath = @"C:\nao existe\jogo.exe";
        atalho.Save();
        bool achouBotao = false;
        Func<string, bool, string> falhar = (arquivo, ligado) =>
        {
            string lido = null;
            int voltas = 0;
            using (var espia = new System.Windows.Forms.Timer { Interval = 200, Enabled = true })
            {
                espia.Tick += (s, e) =>
                {
                    // Só os avisos deste processo: o Otimizador aberto pelo usuário tem o mesmo título.
                    IntPtr aviso = IntPtr.Zero;
                    int dono = 0;
                    do { aviso = FindWindowExW(IntPtr.Zero, aviso, "#32770", j.Text); if (aviso != IntPtr.Zero) GetWindowThreadProcessId(aviso, out dono); } while (aviso != IntPtr.Zero && dono != Process.GetCurrentProcess().Id);
                    if (aviso == IntPtr.Zero || ++voltas < 4) return; // espera o Windows desenhar, senão a foto sai preta
                    var t = new System.Text.StringBuilder(2000);
                    GetWindowTextW(GetDlgItem(aviso, 0xFFFF), t, t.Capacity);
                    if (t.Length == 0) return; // o Windows ainda não escreveu o texto: tenta na próxima volta
                    lido = t.ToString();
                    Rectangle r;
                    GetWindowRect(aviso, out r); // Width e Height trazem a direita e a base
                    using (var b = new Bitmap(r.Width - r.X, r.Height - r.Y))
                    {
                        using (var g = Graphics.FromImage(b)) { var h = g.GetHdc(); PrintWindow(aviso, h, 2); g.ReleaseHdc(h); }
                        b.Save(Path.Combine(args[0], "aviso-" + Path.GetExtension(arquivo).Substring(1) + (ligado ? "" : "-sem-turbo") + ".png"));
                    }
                    // O caminho que o aviso ensina precisa existir.
                    if (ligado) { caixa.Checked = false; achouBotao = controles.Controls.OfType<Button>().Any(x => x.Text.StartsWith("Encerrar Modo Turbo") && x.Enabled); foto("aviso-janela.png"); caixa.Checked = true; }
                    PostMessageW(aviso, 0x10, IntPtr.Zero, IntPtr.Zero); // WM_CLOSE
                };
                if (ligado) Sistema.SalvarLinhas("turbo.txt", new[] { "", "Desativado" });
                var t2 = j.prepararTurbo(() => j.TentarJogo(() => { Sistema.AbrirArquivo(arquivo); return ""; }));
                var limite = DateTime.Now.AddSeconds(20);
                while (!t2.IsCompleted && DateTime.Now < limite) { Application.DoEvents(); Thread.Sleep(20); }
                File.Delete(Path.Combine(Sistema.Pasta, "turbo.txt"));
            }
            Console.WriteLine("       " + (lido ?? "(nenhum aviso)").Replace("\n", "\n       "));
            return lido ?? "";
        };
        foreach (string quebrado in new[] { semJogo, semAlvo })
        {
            string lido = falhar(quebrado, true);
            Verificar(lido.StartsWith("O modo jogo não ligou: ") && lido.Contains("O Modo Turbo continua ligado") && lido.Contains("atalho do jogo está quebrado") == (quebrado == semAlvo) && !Sistema.ModoJogo && Sistema.AreaDeTrabalhoAberta, "aviso quando o jogo não abre (" + Path.GetExtension(quebrado) + ")");
        }
        // Jogo já aberto: avisa antes de tudo, e cancelar não muda nada.
        string aberto = "otimizador-aberto-" + Process.GetCurrentProcess().Id, exeAberto = Path.Combine(Path.GetTempPath(), aberto + ".exe");
        File.Copy(Application.ExecutablePath, exeAberto, true);
        var jaAberto = Process.Start(new ProcessStartInfo(exeAberto, "--jogo-falso") { UseShellExecute = false });
        try
        {
            for (int i = 0; i < 100 && jaAberto.MainWindowHandle == IntPtr.Zero; i++) { Thread.Sleep(100); jaAberto.Refresh(); }
            var avisos = new List<string>();
            int esperas = 0;
            using (var espia = new System.Windows.Forms.Timer { Interval = 200, Enabled = true })
            {
                espia.Tick += (s, e) =>
                {
                    IntPtr aviso = IntPtr.Zero;
                    int dono = 0;
                    do { aviso = FindWindowExW(IntPtr.Zero, aviso, "#32770", j.Text); if (aviso != IntPtr.Zero) GetWindowThreadProcessId(aviso, out dono); } while (aviso != IntPtr.Zero && dono != Process.GetCurrentProcess().Id);
                    if (aviso == IntPtr.Zero || ++esperas < 4) return;
                    var t = new System.Text.StringBuilder(2000);
                    GetWindowTextW(GetDlgItem(aviso, 0xFFFF), t, t.Capacity);
                    avisos.Add(t.ToString());
                    Rectangle r;
                    GetWindowRect(aviso, out r);
                    using (var b = new Bitmap(r.Width - r.X, r.Height - r.Y))
                    {
                        using (var g = Graphics.FromImage(b)) { var h = g.GetHdc(); PrintWindow(aviso, h, 2); g.ReleaseHdc(h); }
                        b.Save(Path.Combine(args[0], "aviso-aberto.png"));
                    }
                    PostMessageW(aviso, 0x111, (IntPtr)7, IntPtr.Zero); // "Não", se for a pergunta errada
                    PostMessageW(aviso, 0x111, (IntPtr)2, IntPtr.Zero); // Cancelar
                };
                var t3 = j.Jogar(exeAberto);
                var limite = DateTime.Now.AddSeconds(20);
                while (!t3.IsCompleted && DateTime.Now < limite) { Application.DoEvents(); Thread.Sleep(20); }
                Verificar(t3.IsCompleted && t3.Result == null && avisos.Count > 0 && avisos[0].StartsWith("JÁ ESTÁ ABERTO: " + aberto) && !Sistema.ModoJogo && !Sistema.TurboLigado && !jaAberto.HasExited, "avisa que o jogo já está aberto, e cancelar não muda nada");
            }
        }
        finally { jaAberto.Kill(); jaAberto.WaitForExit(); for (int i = 0; i < 20 && File.Exists(exeAberto); i++) try { File.Delete(exeAberto); } catch (UnauthorizedAccessException) { Thread.Sleep(100); } }
        caixa.Checked = false;
        Verificar(achouBotao, "botão que o aviso manda clicar existe");
        string semTurbo = falhar(semJogo, false);
        Verificar(semTurbo != "" && !semTurbo.ToLower().Contains("turbo"), "sem turbo ligado, o aviso não fala dele");
        Action bombear = () => { for (int i = 0; i < 10; i++) { Application.DoEvents(); Thread.Sleep(20); } };
        // Monitoramento: um jogo falso a 100 FPS com um quadro lento a cada cem; nada pede administrador.
        const int falso = 999999;
        long agora = Stopwatch.GetTimestamp(), ms = Stopwatch.Frequency / 1000, t0 = agora - 20000 * ms;
        Sistema.MedirPrograma(falso);
        for (int i = 0; t0 < agora - 100 * ms; i++) { t0 += (i % 100 == 99 ? 50 : 10) * ms; Sistema.AnotarQuadro(falso, t0, false); Sistema.AnotarQuadro(falso, t0 + ms, true); Sistema.AnotarQuadro(1234, t0, false); }
        var quadros = Sistema.TemposDeQuadro(falso);
        var conta = new Dictionary<string, float>();
        Sistema.CalcularFps(quadros, conta);
        Verificar(conta["fps"] > 93 && conta["fps"] < 101 && Math.Abs(conta["low"] - 20) < 1, "FPS e 1% low (" + conta["fps"].ToString("N1") + " e " + conta["low"].ToString("N1") + ")");
        Sistema.MedirPrograma(1234);
        Sistema.AnotarQuadro(1234, Stopwatch.GetTimestamp(), true);
        Verificar(Sistema.TemposDeQuadro(falso).Count == 0 && Sistema.TemposDeQuadro(1234).Count == 0, "trocar de jogo zera a contagem");
        conta.Clear();
        Sistema.CalcularFps(new List<float>(), conta);
        Verificar(conta.Count == 0, "sem quadros, sem FPS");
        // Temperatura: limite de 100 °C e 58 de folga; leitura inválida; Ryzen comum, com desconto fixo e sem resposta.
        Verificar(Sistema.TemperaturaIntel(100L << 16, 0x80000000L | 58L << 16) == 42 && float.IsNaN(Sistema.TemperaturaIntel(100L << 16, 58L << 16)) && float.IsNaN(Sistema.TemperaturaIntel(null, 1)), "temperatura Intel");
        Verificar(Sistema.TemperaturaRyzen(500L << 21, "Ryzen 5 5600X") == 62.5f && Sistema.TemperaturaRyzen(800L << 21 | 0x80000, "Ryzen 7 2700X") == 41 && Sistema.TemperaturaRyzen(500L << 21, "Ryzen 7 1700X") == 42.5f && float.IsNaN(Sistema.TemperaturaRyzen(null, "")), "temperatura AMD");
        Verificar(string.Join("|", Sistema.SepararLinha("\"C:\\Program Files\\PawnIO\\x.exe\" -uninstall")) == @"C:\Program Files\PawnIO\x.exe|-uninstall" && string.Join("|", Sistema.SepararLinha(@"C:\Program Files\a.exe /x /s")) == @"C:\Program Files\a.exe|/x /s" && Sistema.SepararLinha(null)[0] == "", "separar o comando de desinstalar");
        bool recusou = false;
        try { Sistema.Conferir(new MemoryStream(new byte[] { 1 }), new string('0', 64)); } catch (Exception) { recusou = true; }
        Sistema.Conferir(new MemoryStream(new byte[0]), "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855");
        Verificar(recusou, "arquivo baixado diferente é recusado");
        if (!Sistema.DriverInstalado) Verificar(Sistema.ServirTemperatura(Process.GetCurrentProcess().Id, "nao-existe", "") == 3, "sem driver, o leitor só avisa");
        // Gráfico: 1 ms de variação quase não mexe a linha; uma travada continua visível.
        Func<float, int> altura = pico =>
        {
            using (var b = new Bitmap(200, 100))
            {
                using (var g = Graphics.FromImage(b)) { g.Clear(Color.Black); Grafico.Desenhar(g, new Rectangle(0, 0, 200, 100), Enumerable.Range(0, 100).Select(i => i == 50 ? pico : 10f).ToList(), Color.White, 50); }
                return 80 - Enumerable.Range(0, 100).First(y => Enumerable.Range(0, 200).Any(x => b.GetPixel(x, y).R > 128));
            }
        };
        Verificar(altura(11) <= 4 && altura(45) > 50, "gráfico esconde variação pequena e mostra travada (" + altura(11) + " e " + altura(45) + ")");
        var nomes = new[] { "12th Gen Intel(R) Core(TM) i5-12400F", "Intel(R) Core(TM) i7-9700K CPU @ 3.60GHz", "Intel(R) Core(TM) Ultra 7 265K", "AMD Ryzen 5 5600X 6-Core Processor", "AMD Radeon RX 580 2048SP", "NVIDIA GeForce RTX 4060 Ti", "AMD Radeon(TM) Graphics" };
        Console.WriteLine("       " + string.Join("; ", nomes.Select(Sistema.NomeCurto)));
        Verificar(string.Join("|", nomes.Take(6).Select(Sistema.NomeCurto)) == "i5-12400F|i7-9700K|Ultra 7 265K|Ryzen 5 5600X|RX 580 2048SP|RTX 4060 Ti" && Sistema.NomeCurto(nomes[6]) != "", "nomes curtos da CPU e da placa");
        Verificar(new Sensor { Curto = "GPU", Peca = () => null }.Rotulo == "GPU" && new Sensor { Curto = "GPU", Peca = () => Sistema.NomeCurto("Microsoft Basic Display Adapter") }.Rotulo == "GPU" && new Sensor { Curto = "CPU", Peca = () => "i5-12400F" }.Rotulo == "i5-12400F", "peça não reconhecida aparece como CPU ou GPU");
        var sensor = new Sensor();
        foreach (float v in new[] { float.NaN, 5, 9, 2, float.NaN }) sensor.Anotar(v);
        for (int i = 0; i < 200; i++) sensor.Anotar(4);
        Verificar(sensor.Minimo == 2 && sensor.Maximo == 9 && sensor.Historico.Count == 205, "mínimo, máximo e histórico");
        Sistema.LerSensores();
        Thread.Sleep(300);
        var lidos = Sistema.LerSensores();
        Console.WriteLine("       " + string.Join("; ", lidos.Select(x => x.Key + "=" + x.Value.ToString("N1"))));
        Verificar(lidos["cpu"] >= 0 && lidos["cpu"] <= 100 && lidos["ram"] > 0, "sensores do processador e da memória");

        var pagMonitor = paginas.Single(p => p.Text == "Monitoramento");
        Verificar(paginas.IndexOf(pagMonitor) == paginas.Count - 2, "Monitoramento fica antes da Restauração");
        var monitor = j.Monitor;
        Console.WriteLine("       este PC não informa: " + string.Join(", ", Sistema.Faltam()));
        Verificar(!Sistema.Faltam().Any(lidos.ContainsKey) && new[] { "gputemp", "gpuclock", "gpuwatt" }.All(id => lidos.ContainsKey(id) != Sistema.Faltam().Contains(id)), "só fica de fora o que não tem leitura");
        var listaMonitor = ((Pagina)pagMonitor.Tag).Lista;
        abas.SelectedTab = pagMonitor;
        Verificar(listaMonitor.CheckedItems.Count == 7, "itens marcados de início");
        int ligouFps = 0;
        monitor.LigarFps = () => ligouFps++;
        listaMonitor.Items.Cast<ListViewItem>().Single(l => l.Text == "Memória de vídeo em uso").Checked = true;
        listaMonitor.Items[0].Checked = false;
        Verificar(string.Join(" ", Sistema.LerLinhas("monitor.txt").Skip(1)) == "low grafico gpu gputemp vram cpu ram", "escolha do que aparece é salva");
        Sistema.PararFps();
        listaMonitor.Items[0].Checked = true;
        bombear();
        Verificar(monitor.Painel.Linhas.Last().Id == "grafico" && monitor.Sensores.Any(x => x.Id == "cputemp"), "gráfico embaixo no jogo e temperatura da CPU na lista");
        int pedidos = 0;
        monitor.LigarTemperatura = () => pedidos++;
        Verificar(monitor.Sensores.All(x => listaMonitor.Items.Cast<ListViewItem>().Any(l => l.Text == x.Nome) != Sistema.Faltam().Contains(x.Id)), "a lista não mostra o que o PC não informa");
        Verificar(ligouFps == 1, "marcar FPS liga o medidor desligado");
        var itemTemp = listaMonitor.Items.Cast<ListViewItem>().Single(l => l.Text == "Processador: temperatura");
        itemTemp.Checked = true;
        bombear();
        int aoMarcar = pedidos;
        ((Pagina)pagMonitor.Tag).AoLer(); // como ao reabrir o programa com ela marcada
        bombear();
        int aoAbrir = pedidos;
        itemTemp.Checked = false;
        ((Pagina)pagMonitor.Tag).AoLer();
        bombear();
        Verificar(aoMarcar == 1 && aoAbrir == 2 && pedidos == 2 && !Sistema.LerLinhas("monitor.txt").Contains("cputemp"), "temperatura da CPU liga ao marcar e ao abrir a tela já marcada");
        var frente = GetForegroundWindow();
        monitor.Alternar();
        for (int i = 0; i < 60; i++) { var f = new Dictionary<string, float>(lidos); foreach (var x in conta) f[x.Key] = x.Value; Sistema.CalcularFps(quadros, f); f["gpu"] = 60 + i % 13 * 3; f["cpu"] = 40 + i % 7 * 4; monitor.Receber(f, quadros); }
        listaMonitor.Items[4].Selected = true;
        bombear();
        var painel = monitor.Painel;
        Console.WriteLine("       painel: visível " + painel.Visible + ", " + painel.Linhas.Count + " linhas, foco igual " + (GetForegroundWindow() == frente) + ", em " + painel.Bounds + ", nomes " + string.Join("; ", painel.Linhas.Where(x => x.Peca != null).Select(x => x.Rotulo)));
        Verificar(painel.Visible && painel.Linhas.Count == 8 && GetForegroundWindow() == frente && Screen.PrimaryScreen.Bounds.Contains(painel.Bounds), "painel aparece na tela sem tirar o foco");
        Verificar((GetWindowLongW(painel.Handle, -20) & 0x080800A8) == 0x080800A8, "painel deixa os cliques passarem e fica por cima");
        foto("monitor.png");
        painel.Quadros = quadros;
        using (var b = new Bitmap(painel.Width, painel.Height)) { painel.DrawToBitmap(b, new Rectangle(Point.Empty, painel.Size)); b.Save(Path.Combine(args[0], "painel.png")); }
        for (int i = 0; i < 15 && !Sistema.FpsAtivo; i++) bombear();
        Console.WriteLine("       medidor de FPS sem administrador: " + (Sistema.FpsAtivo ? "sim" : "não, esta conta precisa de administrador"));
        int desenhos = 0;
        painel.Paint += (s, e) => desenhos++;
        for (var fluido = Stopwatch.StartNew(); fluido.ElapsedMilliseconds < 1000; Thread.Sleep(5)) Application.DoEvents();
        Verificar(desenhos >= 12, "painel fluido (" + desenhos + " desenhos em 1 s)");
        PostMessageW(painel.Handle, 0x312, (IntPtr)1, IntPtr.Zero); // a tecla de atalho
        bombear();
        Verificar(!painel.Visible, "atalho esconde o painel");
        PostMessageW(painel.Handle, 0x312, (IntPtr)1, IntPtr.Zero);
        bombear();
        Verificar(painel.Visible, "atalho mostra o painel");
        monitor.Alternar();
        // Atualização automática: mantém marcas e linhas, salva a escolha e para no modo turbo.
        abas.SelectedIndex = 2;
        bombear();
        var abertosPag = (Pagina)abas.SelectedTab.Tag;
        Action<Pagina> renovar = q => { while (q.Renovando) bombear(); var t = q.Renovar(); while (!t.IsCompleted) bombear(); };
        var linha = abertosPag.Lista.Items[0];
        linha.Checked = true;
        renovar(abertosPag);
        Verificar(abertosPag.Lista.Items.Contains(linha) && linha.Checked && Sistema.LerLinhas("fechar.txt").SequenceEqual(new[] { linha.Text }), "atualizar sozinho mantém a marca, e a escolha fica salva");
        var relida = abertosPag.Rodar(null);
        while (!relida.IsCompleted) bombear();
        Verificar(abertosPag.Marcados.Count == 1 && abertosPag.Marcados[0].Nome == linha.Text, "escolha salva volta marcada");
        abertosPag.Lista.CheckedItems[0].Checked = false;
        Verificar(Sistema.LerLinhas("fechar.txt").Length == 0, "desmarcar apaga da escolha salva");
        abas.SelectedIndex = 3;
        bombear();
        var inicio = (Pagina)abas.SelectedTab.Tag;
        Func<bool> atualizou = () => { while (inicio.Renovando) bombear(); var antiga = inicio.LidaEm = DateTime.Now.AddMinutes(-1); for (var w = Stopwatch.StartNew(); w.ElapsedMilliseconds < 2600 && inicio.LidaEm == antiga;) bombear(); return inicio.LidaEm != antiga; };
        bool viva = atualizou();
        Sistema.SalvarLinhas("turbo.txt", new[] { "", "Desativado" });
        bool noTurbo = atualizou();
        File.Delete(Path.Combine(Sistema.Pasta, "turbo.txt"));
        Verificar(viva && !noTurbo && atualizou(), "tela se atualiza sozinha, para no turbo e volta depois");
        renovar(inicio);
        var pintura = new Pintura(inicio.Lista);
        renovar(inicio);
        bombear();
        pintura.ReleaseHandle();
        abas.SelectedIndex = 0;
        var visao = (Pagina)abas.SelectedTab.Tag;
        while (!visao.Lista.Enabled || visao.Renovando) bombear();
        bombear();
        var pinturaVisao = new Pintura(visao.Lista);
        string segundo = visao.Lista.Items.Cast<ListViewItem>().Single(l => l.Text == "Ligado há").SubItems[1].Text;
        for (var w = Stopwatch.StartNew(); w.ElapsedMilliseconds < 2200;) bombear();
        pinturaVisao.ReleaseHandle();
        Console.WriteLine("       repintado: " + pintura.Maior.ToString("P0") + " sem mudança, " + pinturaVisao.Maior.ToString("P0") + " com os segundos andando");
        Verificar(pintura.Maior == 0 && pinturaVisao.Maior > 0 && pinturaVisao.Maior < 0.3, "atualizar redesenha só o que mudou");
        Verificar(visao.Lista.Items.Cast<ListViewItem>().Single(l => l.Text == "Ligado há").SubItems[1].Text != segundo, "segundos de Ligado há andam sozinhos");
        var soRam = Sistema.LerSensores(new List<string> { "ram" });
        Verificar(soRam.Count == 1 + (soRam.ContainsKey("cputemp") ? 1 : 0) && soRam.ContainsKey("ram"), "painel do jogo lê só o que mostra");
        abas.SelectedIndex = 0;
        // Ícone perto do relógio: o menu de cada modo, o X que só esconde e o pedido de abrir vindo de outro processo.
        Func<string> menuBandeja = () => { j.MontarMenuBandeja(); return string.Join("|", j.Bandeja.ContextMenuStrip.Items.OfType<ToolStripMenuItem>().Select(i => i.Text)); };
        string menuNormal = menuBandeja();
        var menuJogo = j.Bandeja.ContextMenuStrip.Items.OfType<ToolStripMenuItem>().Single(i => i.Text == "Modo jogo").DropDownItems;
        Verificar(menuNormal == "Abrir o Otimizador|Ligar modo turbo|Modo jogo|Limpar caches e temporários|Sair" && menuJogo[menuJogo.Count - 1].Text == "Adicionar jogo..." && j.Bandeja.Visible && j.Bandeja.Icon != null, "menu perto do relógio");
        j.Bandeja.ContextMenuStrip.Show(j, 300, 100);
        bombear();
        ((ToolStripMenuItem)j.Bandeja.ContextMenuStrip.Items[3]).ShowDropDown();
        bombear();
        using (var b = new Bitmap(j.Bandeja.ContextMenuStrip.Width, j.Bandeja.ContextMenuStrip.Height)) { j.Bandeja.ContextMenuStrip.DrawToBitmap(b, new Rectangle(Point.Empty, b.Size)); b.Save(Path.Combine(args[0], "bandeja.png")); }
        j.Bandeja.ContextMenuStrip.Close();
        Sistema.SalvarLinhas("turbo.txt", new[] { "", "Desativado" });
        string menuTurbo = menuBandeja();
        Sistema.SalvarLinhas("modojogo.txt", new[] { "teste" });
        string menuModoJogo = menuBandeja();
        File.Delete(Path.Combine(Sistema.Pasta, "modojogo.txt"));
        File.Delete(Path.Combine(Sistema.Pasta, "turbo.txt"));
        Verificar(menuTurbo.Contains("|Encerrar Modo Turbo|") && menuModoJogo == "Abrir o Otimizador|Encerrar Modo Turbo", "menu com o turbo e com o modo jogo ligados");
        if (Sistema.AreaDeTrabalhoAberta)
        {
            j.Close();
            bool escondeu = !j.Visible && !j.IsDisposed;
            PostMessageW(j.Handle, Janela.PedidoAbrir, IntPtr.Zero, IntPtr.Zero);
            bombear();
            Verificar(escondeu && j.Visible, "o X esconde a janela e abrir de novo a traz de volta");
        }
        var limpos = Sistema.Limpeza().Select(i => i.Nome).Where(Sistema.CacheOuTemporario).ToList();
        Verificar(limpos.Contains("Temporários do Windows") && limpos.Contains("Cache de miniaturas") && !limpos.Any(n => n.Contains("DirectX") || n.StartsWith("Logs") || n.StartsWith("Downloads")), "limpeza rápida só pega caches e temporários");
        // Limpeza em andamento, com uma tarefa falsa: a tela de espera cobre só a aba dela.
        var pagLimpeza = paginas.Single(p => p.Text == "Limpeza");
        var limpeza = (Pagina)pagLimpeza.Tag;
        var fimLimpeza = new ManualResetEvent(false);
        abas.SelectedTab = pagLimpeza;
        var andamento = limpeza.Rodar(() => { fimLimpeza.WaitOne(); return ""; });
        bombear();
        Verificar(limpeza.Ocupada && limpeza.Espera.Visible && limpeza.TextoEspera.Text.StartsWith("Limpando") && !limpeza.Lista.Enabled && !limpeza.Rodape.Enabled, "limpeza mostra a tela de carregando");
        foto("limpando.png");
        abas.SelectedIndex = 2;
        var outra = (Pagina)abas.SelectedTab.Tag;
        var leitura = outra.Rodar(null);
        while (!leitura.IsCompleted) bombear();
        Verificar(outra.Lista.Enabled && !outra.Espera.Visible && outra.Lista.Items.Count > 0 && limpeza.Ocupada, "outra aba funciona durante a limpeza");
        abas.SelectedTab = pagLimpeza;
        bombear();
        Verificar(limpeza.Espera.Visible, "voltar para a limpeza ainda mostra o carregando");
        string ocupado = j.Ocupado();
        Verificar(ocupado != null && ocupado.Contains("Limpeza"), "fechar no meio da limpeza é bloqueado");
        fimLimpeza.Set();
        while (!andamento.IsCompleted) bombear();
        Verificar(!limpeza.Ocupada && !limpeza.Espera.Visible && limpeza.Lista.Enabled && limpeza.Rodape.Enabled && limpeza.Lista.Items.Count > 0, "lista volta ao terminar a limpeza");
        leitura = outra.Rodar(null);
        Verificar(j.Ocupado() == null, "só ler uma lista não impede de fechar");
        while (!leitura.IsCompleted) bombear();
        andamento = limpeza.Rodar(() => { throw new InvalidOperationException(""); });
        while (!andamento.IsCompleted) bombear();
        Verificar(!limpeza.Ocupada && !limpeza.Espera.Visible && limpeza.Lista.Enabled, "erro na limpeza não prende a tela");
        abas.SelectedIndex = 0;
        caixa.Checked = true;
        Application.DoEvents();
        foto("jogo.png");
        abas.SelectedIndex = 1;
        j.MostrarJogos();
        caixa.Checked = true;
        bombear();
        foto("jogo-opcoes.png");
        caixa.Checked = false;
        for (int i = 0; i < abas.TabCount; i++)
        {
            abas.SelectedIndex = i;
            Application.DoEvents();
            Verificar(abas.TabPages[i].Controls.OfType<ListView>().Single().Items.Count > 0, "aba " + abas.TabPages[i].Text);
            foto("aba" + i + ".png");
            var l = abas.TabPages[i].Controls.OfType<ListView>().Single();
            Verificar(l.Columns.Cast<ColumnHeader>().Sum(c => c.Width) <= l.ClientSize.Width, "colunas cabem em " + abas.TabPages[i].Text);
        }
        // Outro programa pede para fechar as janelas auxiliares; depois, o "Sair" do ícone, com a janela escondida.
        j.Monitor.Painel.Dona.CreateControl();
        PostMessageW(j.Monitor.Painel.Dona.Handle, 0x10, IntPtr.Zero, IntPtr.Zero);
        PostMessageW(j.Monitor.Painel.Handle, 0x10, IntPtr.Zero, IntPtr.Zero);
        bombear();
        Verificar(!j.Monitor.Painel.IsDisposed && j.Monitor.Painel.Owner != null, "o painel do monitoramento não fecha sozinho");
        j.Monitor.Painel.Dona.Dispose(); // como se tivesse sumido antes
        while (j.Ocupado() != null) bombear();
        j.Hide();
        j.MontarMenuBandeja();
        j.Bandeja.ContextMenuStrip.Items.Cast<ToolStripItem>().Last().PerformClick();
        Verificar(j.IsDisposed, "Sair fecha o programa");
    }
}

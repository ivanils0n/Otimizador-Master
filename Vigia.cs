// O que abre sozinho e não é do Windows: inicialização, tarefas agendadas e serviços, com alerta do que parece suspeito.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

static partial class Sistema
{
    const string Normal = "Normal", Verificar = "Conferir", Suspeito = "⚠ Suspeito";
    const string Extensoes = @"\.(?:exe|com|scr|pif|dll|bat|cmd|ps1|vbs|vbe|js|jse|wsf|hta|msi)";
    const string Interpretes = @"\\(cmd|powershell|pwsh|wscript|cscript|mshta)\.exe$";
    const string Aprovados = Base + @"\Explorer\StartupApproved\";

    const string PrefixoServico = "Serviço|", AppDaLoja = "App da Loja";

    class Partida { public Item Item; public string Arquivo, Parametros, Alvo; public bool Janela, Servico; }

    static int doWindows; // quantos ficaram de fora da última lista

    // ---------- De quem é o arquivo ----------

    // Só o instalador do Windows consegue deixar um arquivo em nome dele.
    static bool DoWindows(string arquivo)
    {
        try
        {
            return arquivo.IndexOf(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase) < 0 // pasta dos apps da Loja
                && File.GetAccessControl(arquivo, AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier)).Value == "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464";
        }
        catch (Exception) { return false; } // não existe ou não deixa ler: aparece na lista
    }

    static string Localizar(string nome)
    {
        string a = Environment.ExpandEnvironmentVariables(nome.Trim().Trim('"'));
        if (a.StartsWith(@"\??\")) a = a.Substring(4);
        a = Regex.Replace(a, @"^\\?SystemRoot\\|^(?=system32\\)", m => PastaWindows + "\\", RegexOptions.IgnoreCase);
        try
        {
            if (Path.IsPathRooted(a)) return !File.Exists(a) && File.Exists(a + ".exe") ? a + ".exe" : a;
            foreach (var pasta in new[] { Environment.SystemDirectory, PastaWindows }.Concat((Environment.GetEnvironmentVariable("PATH") ?? "").Split(';')).Where(p => p.Trim() != ""))
                foreach (var f in new[] { a, a + ".exe" })
                    if (File.Exists(Path.Combine(pasta, f))) return Path.Combine(pasta, f);
        }
        catch (ArgumentException) { } // caractere inválido no caminho
        return a;
    }

    // Programa e parâmetros de um .lnk.
    static string[] LerAtalho(string arquivo)
    {
        dynamic atalho = ((dynamic)Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"))).CreateShortcut(arquivo);
        return new string[] { atalho.TargetPath, atalho.Arguments };
    }

    // Programa e parâmetros de uma linha de comando, com ou sem aspas.
    public static string[] SepararLinha(string linha)
    {
        var m = Regex.Match(linha ?? "", "^\\s*(?:\"([^\"]+)\"|(.+?" + Extensoes + ")(?=[\\s,]|$)|(\\S+))\\s*(.*)$", RegexOptions.IgnoreCase | RegexOptions.Singleline);
        return new[] { m.Groups[1].Value + m.Groups[2].Value + m.Groups[3].Value, m.Groups[4].Value };
    }

    public static List<string> ArquivosCitados(string parametros)
    {
        return Regex.Matches(parametros, "\"([^\"]+" + Extensoes + ")\"|'([^']+" + Extensoes + ")'|([^\\s\"',;=]+" + Extensoes + ")(?![\\w.])", RegexOptions.IgnoreCase)
            .Cast<Match>().Select(m => m.Groups[1].Value + m.Groups[2].Value + Regex.Replace(m.Groups[3].Value, @"^[-/]\w+:(?!\\)", "")).ToList(); // -m:arquivo.dll
    }

    // Programa de console: é ele que abre a janela preta. Está no cabeçalho do executável.
    static bool Console_(string arquivo)
    {
        if (Regex.IsMatch(arquivo, @"\.(bat|cmd)$", RegexOptions.IgnoreCase)) return true;
        try
        {
            using (var r = new BinaryReader(File.Open(arquivo, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)))
            {
                r.BaseStream.Position = 0x3C;
                r.BaseStream.Position = r.ReadInt32() + 0x5C;
                return r.ReadUInt16() == 3;
            }
        }
        catch (Exception) { return false; }
    }

    // ---------- Assinaturas ----------

    static readonly Dictionary<string, string[]> assinaturas = new Dictionary<string, string[]>(); // conferir de novo só se o arquivo mudar

    static string ChaveArquivo(string arquivo) { var f = new FileInfo(arquivo); return arquivo.ToLower() + (f.Exists ? "|" + f.Length + "|" + f.LastWriteTimeUtc.Ticks : ""); }

    static void LerAssinaturas(List<string> arquivos)
    {
        var novos = arquivos.Where(a => !assinaturas.ContainsKey(ChaveArquivo(a))).ToList();
        for (int i = 0; i < novos.Count; i += 40) // o Windows limita o tamanho do comando
        {
            var parte = novos.Skip(i).Take(40).ToList();
            string saida;
            PowerShell("foreach($f in " + string.Join(",", parte.Select(Aspas)) + "){ try{ $s=Get-AuthenticodeSignature -LiteralPath $f; $q=''; if($s.SignerCertificate){$q=$s.SignerCertificate.GetNameInfo('SimpleName',$false)}; \"$($s.Status)|$q\" }catch{ 'Erro|' } }", out saida);
            var linhas = saida.Split('\n');
            if (linhas.Length != parte.Count) throw new Exception("O Windows não informou quem fez os programas. Abra a tela de novo.");
            for (int n = 0; n < parte.Count; n++) assinaturas[ChaveArquivo(parte[n])] = linhas[n].Trim().Split(new[] { '|' }, 2);
        }
    }

    // ---------- Parece suspeito? ----------

    // "ferramenta": um programa do próprio Windows (cmd, PowerShell, subst...) usado por outro para fazer o serviço.
    public static string Julgar(string arquivo, string comando, bool ferramenta, bool existe, string assinatura, out string motivo)
    {
        Func<string, string, bool> tem = (texto, padrao) => Regex.IsMatch(texto, padrao, RegexOptions.IgnoreCase);
        bool valida = assinatura == "Valid";
        if (tem(comando, @"stratum\+|xmrig|minerd|cpuminer|nicehash|nanominer|lolminer|phoenixminer|ethminer|donate-level|randomx"))
        { motivo = "O comando tem termos de mineração de criptomoeda."; return Suspeito; }
        if (ferramenta && tem(comando, @"\s[-/]e\w*\s+[a-z0-9+/=]{20,}|DownloadString|DownloadFile|Invoke-WebRequest|\biwr\b|\biex\b|Invoke-Expression|FromBase64|https?://"))
        { motivo = "Usa uma ferramenta do Windows para baixar algo da internet ou esconder o que faz."; return Suspeito; }
        if (!ferramenta && tem(arquivo, @"\\(svchost|lsass|csrss|winlogon|services|explorer|dwm|conhost|taskhostw?|RuntimeBroker|spoolsv|smss|wininit|dllhost|rundll32|sihost|ctfmon)\.exe$"))
        { motivo = "Usa o nome de um programa do Windows, mas não é do Windows."; return Suspeito; }
        if (!existe) { motivo = "O arquivo não foi encontrado. Costuma ser sobra de um programa desinstalado."; return Verificar; }
        if (assinatura == "HashMismatch") { motivo = "O arquivo foi alterado depois de assinado."; return Suspeito; }
        if (!valida && tem(arquivo, @"\\(Temp|AppData|ProgramData|Downloads|\$Recycle\.Bin)\\|\\Users\\Public\\") && !tem(arquivo, @"\\AppData\\Local\\Programs\\"))
        { motivo = "Não tem assinatura e está em uma pasta muito usada por vírus."; return Suspeito; }
        if (!valida) { motivo = "Não tem assinatura: não dá para saber quem fez."; return Verificar; }
        if (tem(comando, @"-w\w*\s+hidden")) { motivo = "Abre com a janela escondida."; return Verificar; }
        if (ferramenta && tem(arquivo, Interpretes)) { motivo = "Executa comandos direto. Leia o comando abaixo."; return Verificar; }
        motivo = ferramenta ? "É um programa do Windows, chamado por este item." : "A assinatura do fabricante é válida.";
        return Normal;
    }

    // ---------- Leitura ----------

    static bool Desativado(RegistryKey raiz, string chave, string nome)
    {
        using (var k = raiz.OpenSubKey(chave))
        {
            var dado = k == null ? null : k.GetValue(nome) as byte[];
            return dado != null && dado.Length > 0 && dado[0] % 2 == 1;
        }
    }

    static void Aprovar(string chave, string nome, bool ligar) { Gravar(chave, nome, new byte[] { (byte)(ligar ? 2 : 3), 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, RegistryValueKind.Binary); }

    // Liga e desliga do mesmo jeito que o Gerenciador de Tarefas.
    static void Aprovacao(Item i, bool usuario, string chave, string nome)
    {
        i.Status = Desativado(usuario ? Registry.CurrentUser : Registry.LocalMachine, chave, nome) ? "Desativado" : "Ativo";
        if (usuario) { i.Direto = ligar => Aprovar(chave, nome, ligar); return; }
        Func<int, string> gravar = n => "[Microsoft.Win32.Registry]::LocalMachine.CreateSubKey(" + Aspas(chave) + ").SetValue(" + Aspas(nome) + ",[byte[]](" + n + ",0,0,0,0,0,0,0,0,0,0,0),'Binary')";
        i.Ligar = gravar(2);
        i.Desligar = gravar(3);
    }

    static string Copia(string nome, string extensao)
    {
        Directory.CreateDirectory(Dados("removidos"));
        string inicio = Path.Combine(Dados("removidos"), DateTime.Now.ToString("yyyy-MM-dd HHmmss ") + Regex.Replace(nome, @"[^\w .-]", "_")), arquivo = inicio + extensao;
        for (int n = 2; File.Exists(arquivo); n++) arquivo = inicio + " (" + n + ")" + extensao; // dois itens com o mesmo nome
        return arquivo;
    }

    // Um .reg que devolve só este valor com dois cliques.
    public static string ArquivoReg(string chave, string nome, string valor, bool expandir)
    {
        string hex = BitConverter.ToString(Encoding.Unicode.GetBytes(valor + "\0")).Replace("-", ",").ToLower();
        return "Windows Registry Editor Version 5.00\r\n\r\n[" + chave + "]\r\n\"" + nome.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"=hex(" + (expandir ? 2 : 1) + "):" + hex + "\r\n";
    }

    static IEnumerable<Partida> PartidasRegistro()
    {
        foreach (bool usuario in new[] { true, false })
            foreach (var x in new[] { new[] { Base + @"\Run", "Run" }, new[] { @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", "Run32" }, new[] { Base + @"\RunOnce", null }, new[] { @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\RunOnce", null } })
            {
                if (usuario && x[0].Contains("WOW6432Node")) continue; // no usuário é a mesma chave
                var raiz = usuario ? Registry.CurrentUser : Registry.LocalMachine;
                using (var k = raiz.OpenSubKey(x[0]))
                {
                    if (k == null) continue;
                    foreach (var nome in k.GetValueNames().Where(n => n != ""))
                    {
                        string valor = Convert.ToString(k.GetValue(nome, "", RegistryValueOptions.DoNotExpandEnvironmentNames)), n = nome, chave = x[0];
                        bool expandir = k.GetValueKind(nome) == RegistryValueKind.ExpandString;
                        var i = new Item { Nome = nome, Detalhe = "Ao entrar", Chave = raiz.Name + "\\" + chave + "|" + nome, Status = "Ativo" };
                        if (x[1] != null) Aprovacao(i, usuario, Aprovados + x[1], nome);
                        else { i.Detalhe = "Só na próxima vez"; i.SemDesligar = "abre só mais uma vez e sai sozinho. Se quiser, remova."; }
                        i.Copiar = () => File.WriteAllText(Copia(n, ".reg"), ArquivoReg(raiz.Name + "\\" + chave, n, valor, expandir), Encoding.Unicode);
                        if (usuario) i.Apagar = () => { using (var w = Registry.CurrentUser.OpenSubKey(chave, true)) w.DeleteValue(n, false); };
                        else i.Remover = "[Microsoft.Win32.Registry]::LocalMachine.OpenSubKey(" + Aspas(chave) + ",$true).DeleteValue(" + Aspas(n) + ",$false)";
                        var c = SepararLinha(valor);
                        yield return new Partida { Item = i, Arquivo = c[0], Parametros = c[1], Janela = true };
                    }
                }
            }
    }

    static IEnumerable<Partida> PartidasPasta()
    {
        foreach (bool usuario in new[] { true, false })
        {
            string pasta = Environment.GetFolderPath(usuario ? Environment.SpecialFolder.Startup : Environment.SpecialFolder.CommonStartup);
            if (!Directory.Exists(pasta)) continue;
            foreach (var f in Directory.GetFiles(pasta).Where(f => Path.GetFileName(f).ToLower() != "desktop.ini"))
            {
                string arquivo = f, nome = Path.GetFileName(f), alvo = f, parametros = "";
                if (nome.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                {
                    var atalho = LerAtalho(f);
                    if (atalho[0] != "") { alvo = atalho[0]; parametros = atalho[1]; }
                }
                var i = new Item { Nome = Path.GetFileNameWithoutExtension(f), Detalhe = "Ao entrar", Chave = f };
                Aprovacao(i, usuario, Aprovados + "StartupFolder", nome);
                i.Copiar = () => File.Copy(arquivo, Copia(Path.GetFileNameWithoutExtension(arquivo), Path.GetExtension(arquivo)));
                if (usuario) i.Apagar = () => File.Delete(arquivo); else i.Remover = "Remove-Item -LiteralPath " + Aspas(arquivo) + " -Force";
                yield return new Partida { Item = i, Arquivo = alvo, Parametros = parametros, Janela = true };
            }
        }
    }

    static IEnumerable<Partida> PartidasTarefas()
    {
        dynamic agenda = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service"));
        agenda.Connect();
        var pastas = new Queue<dynamic>();
        pastas.Enqueue(agenda.GetFolder("\\"));
        while (pastas.Count > 0)
        {
            dynamic pasta = pastas.Dequeue();
            var aqui = new List<Partida>();
            try
            {
                foreach (dynamic p in pasta.GetFolders(0)) pastas.Enqueue(p);
                foreach (dynamic t in pasta.GetTasks(1)) // 1 = inclui as ocultas
                    try { aqui.AddRange(PartidasTarefa(t)); } catch (Exception) { } // tarefa estragada: segue para a próxima
            }
            catch (Exception) { } // pasta que só o administrador lê
            foreach (var p in aqui) yield return p;
        }
    }

    static List<Partida> PartidasTarefa(dynamic t)
    {
        var lista = new List<Partida>();
        string caminho = t.Path, nome = t.Name, xml = null;
        dynamic d = t.Definition;
        var gatilhos = new List<int>();
        foreach (dynamic g in d.Triggers) gatilhos.Add((int)g.Type);
        string quando = gatilhos.Contains(8) ? "Tarefa, ao ligar o PC" : gatilhos.Contains(9) || gatilhos.Contains(11) ? "Tarefa, ao entrar" : gatilhos.Any(g => g >= 1 && g <= 5) ? "Tarefa, com hora marcada" : "Tarefa, em outros momentos";
        int conta = (int)d.Principal.LogonType;
        foreach (dynamic a in d.Actions)
        {
            if ((int)a.Type != 0) continue; // 0 = abrir programa
            if (xml == null) xml = t.Xml;
            string copia = xml, tarefa = "$s=New-Object -ComObject Schedule.Service; $s.Connect(); $s.GetFolder('\\')";
            string limpo = Regex.Replace(nome, @"[-_ ]?S-1-5-[\d-]+|\{[0-9A-F-]{36}\}", "", RegexOptions.IgnoreCase);
            var i = new Item
            {
                Nome = limpo == "" ? nome : limpo, Detalhe = quando, Chave = caminho, Status = (bool)t.Enabled ? "Ativo" : "Desativado",
                Ligar = tarefa + ".GetTask(" + Aspas(caminho) + ").Enabled=$true", Desligar = tarefa + ".GetTask(" + Aspas(caminho) + ").Enabled=$false",
                Remover = tarefa + ".DeleteTask(" + Aspas(caminho) + ",0)", Copiar = () => File.WriteAllText(Copia(nome, ".xml"), copia, Encoding.Unicode)
            };
            lista.Add(new Partida { Item = i, Arquivo = (string)a.Path ?? "", Parametros = (string)a.Arguments ?? "", Janela = conta == 3 || conta == 4 || conta == 6 }); // nas outras contas a janela não aparece para você
        }
        return lista;
    }

    static RegistryKey AbrirServico(RegistryKey raiz, string nome)
    {
        try { return raiz.OpenSubKey(nome); }
        catch (System.Security.SecurityException) { return null; } // só o administrador lê
    }

    static IEnumerable<Partida> PartidasServicos()
    {
        const string servicos = @"SYSTEM\CurrentControlSet\Services";
        var desligados = LerLinhas("servicos-desligados.txt");
        using (var raiz = Registry.LocalMachine.OpenSubKey(servicos))
            foreach (var nome in raiz.GetSubKeyNames())
            {
                string n = nome, comando;
                int inicio;
                bool atrasado; // "Automático (Atraso na Inicialização)": sem isto, religar deixaria o PC mais lento ao ligar
                using (var k = AbrirServico(raiz, nome))
                {
                    if (k == null) continue;
                    object s = k.GetValue("Start"), tipo = k.GetValue("Type");
                    comando = Convert.ToString(k.GetValue("ImagePath"));
                    if (!(s is int) || !(tipo is int) || (int)tipo < 16 || comando == "") continue; // menor que 16 = driver
                    inicio = (int)s;
                    atrasado = 1.Equals(k.GetValue("DelayedAutostart"));
                    try
                    {
                        using (var p = k.OpenSubKey("Parameters")) // serviço que mora dentro do svchost
                        {
                            string dll = p == null ? "" : Convert.ToString(p.GetValue("ServiceDll"));
                            if (dll != "") comando = "\"" + dll + "\"";
                        }
                    }
                    catch (System.Security.SecurityException) { } // só o administrador lê: fica o programa principal
                }
                if (inicio != 2 && !(inicio == 4 && desligados.Contains(nome))) continue;
                string sc = "sc.exe config " + Aspas(nome) + " start= ", falhou = "; if($LASTEXITCODE){throw 'sc'}";
                var i = new Item
                {
                    Nome = nome, Detalhe = "Serviço, ao ligar o PC", Chave = PrefixoServico + nome, Status = inicio == 2 ? "Ativo" : "Desativado",
                    Ligar = sc + (atrasado ? "delayed-auto" : "auto") + falhou, Desligar = sc + "disabled" + falhou, Remover = "sc.exe delete " + Aspas(nome) + falhou,
                    Copiar = () => { string s; if (Executar("reg.exe", "export \"HKLM\\" + servicos + "\\" + n + "\" \"" + Copia(n, ".reg") + "\" /y", out s) != 0) throw new Exception("não consegui guardar a cópia."); }
                };
                var c = SepararLinha(comando);
                yield return new Partida { Item = i, Arquivo = c[0], Parametros = c[1], Servico = true };
            }
    }

    // Lugares que programas comuns não usam. Só avisa: um erro aqui impediria de entrar no Windows.
    static IEnumerable<Partida> PartidasRaras()
    {
        const string chave = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon", trava = "fica em uma parte delicada do Windows. Verifique com o antivírus.";
        string casca = Convert.ToString(LerMaquina(chave, "Shell")), entrada = Convert.ToString(LerMaquina(chave, "Userinit")), minha = Convert.ToString(Ler(chave, "Shell"));
        if (!Regex.IsMatch(casca, @"^\s*(explorer\.exe)?\s*$", RegexOptions.IgnoreCase)) yield return Rara("Área de trabalho trocada", casca, trava);
        if (!Regex.IsMatch(minha, @"^\s*(explorer\.exe)?\s*$", RegexOptions.IgnoreCase)) yield return Rara("Área de trabalho trocada (usuário)", minha, trava);
        if (!Regex.IsMatch(entrada, @"^\s*([a-z]:\\windows\\system32\\)?userinit\.exe\s*,?\s*$", RegexOptions.IgnoreCase)) yield return Rara("Entrada do Windows trocada", entrada, trava);
        var eventos = new List<Partida>();
        try
        {
            foreach (var o in Wmi("SELECT * FROM CommandLineEventConsumer", @"root\subscription")) eventos.Add(Rara(Texto(o, "Name"), Texto(o, "CommandLineTemplate") == "" ? Texto(o, "ExecutablePath") : Texto(o, "CommandLineTemplate"), trava));
            foreach (var o in Wmi("SELECT * FROM ActiveScriptEventConsumer", @"root\subscription")) eventos.Add(Rara(Texto(o, "Name"), "script: " + Texto(o, "ScriptText") + Texto(o, "ScriptFileName"), trava));
        }
        catch (Exception) { } // em alguns PCs só o administrador lê
        foreach (var e in eventos) yield return e;
    }

    // Apps da Loja que abrem ao entrar. State 2 = ativo, 1 = desativado pelo usuário; os demais são definidos pelo app ou por política.
    static IEnumerable<Item> PartidasLoja()
    {
        using (var loja = Registry.CurrentUser.OpenSubKey(Loja))
            foreach (var app in loja == null ? new string[0] : loja.GetSubKeyNames())
                using (var k = loja.OpenSubKey(app))
                    foreach (var tarefa in k == null ? new string[0] : k.GetSubKeyNames()) // desinstalado durante a leitura
                    {
                        string chave = Loja + "\\" + app + "\\" + tarefa;
                        object estado = Ler(chave, "State");
                        if (1.Equals(estado) || 2.Equals(estado)) yield return ItemLoja(app.Split('_')[0], chave, (int)estado);
                    }
    }

    public static Item ItemLoja(string nome, string chave, int estado)
    {
        return new Item { Nome = nome, Status = estado == 2 ? "Ativo" : "Desativado", Aviso = Normal, Detalhe = "Ao entrar", Extra = AppDaLoja, Chave = chave,
            Direto = ligar => Gravar(chave, "State", ligar ? 2 : 1, RegistryValueKind.DWord), Exame = nome + ": " + Normal + "\r\nApp da Loja que abre quando você entra no Windows.\r\nLocal: " + chave };
    }

    static Partida Rara(string nome, string comando, string trava)
    {
        var c = SepararLinha(comando);
        return new Partida { Item = new Item { Nome = nome, Status = "Ativo", Detalhe = "Escondido no Windows", Chave = "Raro|" + nome, Trava = trava }, Arquivo = c[0], Parametros = c[1] };
    }

    static List<Item> ultimas;
    static DateTime ultimasEm;

    // Duas telas podem pedir ao mesmo tempo: uma leitura por vez.
    public static List<Item> Partidas()
    {
        lock (assinaturas)
        {
            ultimas = LerPartidas();
            ultimasEm = DateTime.Now;
            return ultimas;
        }
    }

    static List<Item> LerPartidas()
    {
        int fora = 0;
        var lista = new List<Partida>();
        foreach (var p in PartidasRegistro().Concat(PartidasPasta()).Concat(PartidasTarefas()).Concat(PartidasServicos()).Concat(PartidasRaras()))
        {
            p.Arquivo = p.Alvo = Localizar(p.Arquivo);
            if (DoWindows(p.Arquivo))
            {
                var citados = ArquivosCitados(p.Parametros).Select(Localizar).ToList();
                string deFora = citados.FirstOrDefault(a => !DoWindows(a));
                bool semExplicacao = Regex.IsMatch(p.Parametros, @"https?:|[&|]") || citados.Count == 0 && Regex.IsMatch(p.Arquivo, Interpretes, RegexOptions.IgnoreCase);
                bool avulso = !p.Servico && !p.Item.Chave.StartsWith(@"\Microsoft\") && p.Parametros != ""; // alguém pôs um programa do Windows para abrir com uma ordem própria
                if (p.Item.Trava == null && deFora == null && !semExplicacao && !avulso) { fora++; continue; }
                if (deFora != null) p.Alvo = deFora;
            }
            lista.Add(p);
        }
        Func<string, bool> daLoja = a => a.IndexOf(@"\Microsoft\WindowsApps\", StringComparison.OrdinalIgnoreCase) > 0 && new FileInfo(a).Length == 0; // atalho de app da Loja: não tem o que assinar
        LerAssinaturas(lista.Select(p => p.Alvo).Where(a => File.Exists(a) && !daLoja(a)).Distinct(StringComparer.OrdinalIgnoreCase).ToList());

        var itens = new List<Item>();
        foreach (var p in lista)
        {
            bool existe = File.Exists(p.Alvo), ferramenta = DoWindows(p.Arquivo);
            string[] a;
            if (existe && daLoja(p.Alvo)) a = new[] { "Valid", AppDaLoja };
            else if (!existe || !assinaturas.TryGetValue(ChaveArquivo(p.Alvo), out a)) a = new[] { "", "" }; // sumiu ou foi trocado agora: a próxima leitura acerta
            bool valida = a[0] == "Valid";
            if (valida && a[1].StartsWith("Microsoft Windows") && p.Alvo.IndexOf(@"\Microsoft\Windows Defender\", StringComparison.OrdinalIgnoreCase) > 0) { fora++; continue; } // o antivírus do Windows
            var i = p.Item;
            string motivo, comando = (p.Arquivo + " " + p.Parametros).Trim();
            i.Aviso = Julgar(p.Alvo, comando, ferramenta, existe, a[0], out motivo);
            if (p.Item.Chave.StartsWith("Raro|")) { i.Aviso = Suspeito; motivo = "Programas comuns não usam este lugar para abrir."; }
            i.Extra = valida ? a[1] : existe ? "Sem assinatura" : "Arquivo não encontrado";
            bool preta = p.Janela && Console_(p.Arquivo);
            if (preta) i.Detalhe += ", janela preta";
            if (i.Trava == null && i.Aviso != Suspeito)
            {
                if (p.Servico && valida && (a[1].Contains("Hardware Compatibility") || Essencial(Path.GetFileNameWithoutExtension(p.Alvo)))) i.Trava = "é driver, antivírus ou rede. Desligar pode quebrar o PC.";
                else if (ferramenta && i.Chave.StartsWith(@"\Microsoft\Windows\")) i.Trava = "é uma tarefa do Windows.";
            }
            i.Exame = i.Nome + ": " + i.Aviso + "\r\n" + motivo
                + (i.Aviso == Normal ? "" : i.Aviso == Suspeito ? "\r\nNão é certeza de vírus. Se você não conhece, desligue e passe o antivírus no arquivo." : "\r\nSe você conhece, tudo bem. Se não, desligue e veja se faz falta.")
                + (preta ? "\r\nPode abrir e fechar uma janela preta rapidamente." : "") + (i.Trava == null ? "" : "\r\nNão mexo neste: " + i.Trava)
                + "\r\n\r\nComando: " + comando + (p.Alvo == p.Arquivo ? "" : "\r\nArquivo: " + p.Alvo) + "\r\nFeito por: " + i.Extra + "\r\nLocal: " + i.Chave;
            i.Exe = ferramenta && p.Alvo == p.Arquivo || !p.Alvo.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? null : p.Alvo; // cmd e afins: não dá para saber qual aberto é deste item
            itens.Add(i);
        }
        doWindows = fora;
        itens.AddRange(PartidasLoja());
        return itens;
    }

    public static string ResumoPartidas(List<Item> itens)
    {
        int s = itens.Count(i => i.Aviso == Suspeito), c = itens.Count(i => i.Aviso == Verificar);
        return (s == 0 ? "Nada suspeito." : "Suspeitos: " + s + ". Comece por eles.") + (c == 0 ? "" : " Para conferir: " + c + ".") + "\r\nClique em uma linha para ver o que ela faz."
            + "\r\n\r\nO que é do próprio Windows não aparece (" + doWindows + " itens).\r\nEsta tela mostra o que abre sozinho; ela não substitui o antivírus.";
    }

    // ---------- Quanto pesa agora ----------

    [DllImport("ntdll.dll")]
    static extern int NtQuerySystemInformation(int tipo, IntPtr dados, int bytes, out int precisa);

    class Aberto { public string Nome; public long Id, Cpu, Memoria; }

    // Todos os processos de uma vez, inclusive serviços, sem administrador; a classe Process não informa o processador deles.
    static List<Aberto> LerAbertos()
    {
        var lista = new List<Aberto>();
        if (IntPtr.Size != 8) return lista; // as posições abaixo são de 64 bits
        int bytes = 1 << 20, erro;
        IntPtr dados;
        while (true)
        {
            int precisa;
            dados = Marshal.AllocHGlobal(bytes);
            erro = NtQuerySystemInformation(5, dados, bytes, out precisa); // SystemProcessInformation
            if (erro != unchecked((int)0xC0000004)) break; // espaço insuficiente
            Marshal.FreeHGlobal(dados);
            bytes = Math.Max(bytes * 2, precisa);
        }
        try
        {
            if (erro != 0) return lista;
            for (IntPtr p = dados; ; )
            {
                IntPtr nome = Marshal.ReadIntPtr(p, 64);
                if (nome != IntPtr.Zero) lista.Add(new Aberto { Nome = Marshal.PtrToStringUni(nome, Marshal.ReadInt16(p, 56) / 2), Cpu = Marshal.ReadInt64(p, 40) + Marshal.ReadInt64(p, 48), Id = Marshal.ReadInt64(p, 80), Memoria = Marshal.ReadInt64(p, 8) }); // sem a parte compartilhada, como no Gerenciador de Tarefas
                int proximo = Marshal.ReadInt32(p);
                if (proximo == 0) return lista;
                p += proximo;
            }
        }
        finally { Marshal.FreeHGlobal(dados); }
    }

    // Caminho de qualquer processo, no formato \Device\HarddiskVolume3\pasta\programa.exe.
    static string CaminhoAberto(long id)
    {
        const int letras = 32000;
        IntPtr pedido = Marshal.AllocHGlobal(24 + letras);
        try
        {
            Marshal.WriteInt64(pedido, id);
            Marshal.WriteInt64(pedido, 8, letras << 16); // tamanho 0, máximo "letras"
            Marshal.WriteIntPtr(pedido, 16, pedido + 24);
            int n;
            return NtQuerySystemInformation(88, pedido, 24, out n) != 0 ? "" : Marshal.PtrToStringUni(pedido + 24, (ushort)Marshal.ReadInt16(pedido, 8) / 2); // SystemProcessIdInformation
        }
        finally { Marshal.FreeHGlobal(pedido); }
    }

    static Dictionary<long, long> cpuAntes = new Dictionary<long, long>();
    static DateTime cpuEm;

    public static string Peso(long bytes, double cpu)
    {
        long mb = bytes >> 20;
        return (mb >= 400 || cpu >= 5 ? "Pesado" : mb >= 100 || cpu >= 1 ? "Médio" : "Leve") + ": " + mb + " MB, " + cpu.ToString("N1") + "%";
    }

    // A lista muda pouco e é cara: relida a cada minuto. O uso é barato e vem a cada chamada.
    public static List<Item> PartidasComUso()
    {
        lock (assinaturas)
        {
            if (ultimas == null || (DateTime.Now - ultimasEm).TotalSeconds > 60) Partidas();
            if ((DateTime.Now - cpuEm).TotalSeconds > 30) // sem uma medida recente para comparar
            {
                cpuAntes = LerAbertos().ToDictionary(p => p.Id, p => p.Cpu);
                cpuEm = DateTime.Now;
                Thread.Sleep(500);
            }
            var abertos = LerAbertos();
            double tempo = Math.Max(1, (DateTime.Now - cpuEm).Ticks) * (double)Environment.ProcessorCount;
            var memoria = new Dictionary<Item, long>();
            foreach (var i in ultimas)
            {
                memoria[i] = 0;
                i.Uso = "—";
                if (i.Exe == null) continue;
                string nome = Path.GetFileName(i.Exe), fim = i.Exe.Substring(2); // sem "C:"
                bool loja = i.Extra == AppDaLoja; // o atalho fica em outra pasta
                var meus = abertos.Where(p => p.Nome.Equals(nome, StringComparison.OrdinalIgnoreCase) && (loja || CaminhoAberto(p.Id).EndsWith(fim, StringComparison.OrdinalIgnoreCase))).ToList();
                if (meus.Count == 0) { i.Uso = "Fechado"; continue; }
                memoria[i] = meus.Sum(p => p.Memoria);
                long antes;
                i.Uso = Peso(memoria[i], meus.Sum(p => cpuAntes.TryGetValue(p.Id, out antes) ? Math.Max(0, p.Cpu - antes) : 0) * 100 / tempo);
            }
            cpuAntes = abertos.ToDictionary(p => p.Id, p => p.Cpu);
            cpuEm = DateTime.Now;
            // Os suspeitos primeiro; depois, os que mais pesam.
            return ultimas.OrderBy(i => i.Aviso == Suspeito ? 0 : i.Aviso == Verificar ? 1 : 2).ThenByDescending(i => memoria[i]).ThenBy(i => i.Nome, StringComparer.CurrentCultureIgnoreCase).ToList();
        }
    }

    // ---------- Desligar e remover ----------

    static List<string> Travas(ref List<Item> itens, Func<Item, string> trava)
    {
        var avisos = itens.Where(i => trava(i) != null).Select(i => i.Nome + ": " + trava(i)).Distinct().ToList();
        itens = itens.Where(i => trava(i) == null).GroupBy(i => i.Chave).Select(g => g.First()).ToList(); // tarefa com dois programas é uma só
        return avisos;
    }

    public static string InverterPartidas(List<Item> itens)
    {
        var avisos = Travas(ref itens, i => i.Trava ?? i.SemDesligar);
        // Lembra os serviços antes de desligar, para continuarem na lista e poderem voltar mesmo se algo falhar no meio.
        SalvarLinhas("servicos-desligados.txt", LerLinhas("servicos-desligados.txt").Union(itens.Where(i => i.Chave.StartsWith(PrefixoServico)).Select(i => i.Chave.Substring(PrefixoServico.Length))));
        InverterRecursos(itens);
        var depois = Partidas();
        return Erros(avisos.Concat(itens.Where(i => depois.Any(d => d.Chave == i.Chave && d.Status == i.Status)).Select(i => i.Nome + ": o Windows não aceitou a mudança.")));
    }

    public static string RemoverPartidas(List<Item> itens)
    {
        var avisos = Travas(ref itens, i => i.Trava ?? (i.Copiar == null ? "é um app da Loja. Desative aqui ou remova em \"Desinstalar apps\"." : null));
        if (itens.Count == 0) return Erros(avisos);
        foreach (var i in itens) i.Copiar(); // sem cópia, nada é removido
        string erro = null;
        try { ExecutarAdmin(itens.Where(i => i.Remover != null).Select(i => i.Remover).ToList()); }
        catch (System.ComponentModel.Win32Exception) { throw; } // recusou a janela de administrador: nada muda
        catch (Exception) { erro = "O Windows recusou alguma remoção."; }
        foreach (var i in itens.Where(i => i.Apagar != null)) i.Apagar();
        var depois = Partidas();
        var ficaram = itens.Where(i => depois.Any(d => d.Chave == i.Chave)).Select(i => i.Nome + ": não foi removido.").ToList();
        if (ficaram.Count < itens.Count) avisos.Insert(0, "Removidos: " + (itens.Count - ficaram.Count) + ". A cópia está em " + Dados("removidos"));
        return Erros(avisos.Concat(ficaram).Concat(new[] { ficaram.Count == 0 ? null : erro }));
    }
}

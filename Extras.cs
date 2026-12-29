// Limpeza, políticas do Windows, efeitos visuais e zona de risco.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;

static partial class Sistema
{
    // ---------- Comandos de administrador ----------

    // GravarPol grava política, RemoverPol remove, LimparPasta esvazia pasta sem seguir atalhos de pasta (junctions).
    // Só apaga o arquivo que consegue abrir com exclusividade: se algum programa está com ele aberto, fica.
    public const string Funcoes = @"
$raiz='HKLM:\'
function GravarPol($k,$n,$v){ if(-not(Test-Path ($raiz+$k))){New-Item ($raiz+$k) -Force|Out-Null}; New-ItemProperty ($raiz+$k) -Name $n -Value $v -PropertyType DWord -Force|Out-Null }
function RemoverPol($k,$n){ Remove-ItemProperty ($raiz+$k) -Name $n -ErrorAction SilentlyContinue }
function LimparPasta($d){
  $raizPasta=Get-Item -LiteralPath $d -Force -ErrorAction SilentlyContinue
  if(-not $raizPasta -or ($raizPasta.Attributes -band 1024)){return}
  foreach($i in @(Get-ChildItem -LiteralPath $d -Force -ErrorAction SilentlyContinue)){
    if($i.Attributes -band 1024){continue}
    if($i.PSIsContainer){ LimparPasta $i.FullName; try{[IO.Directory]::Delete($i.FullName)}catch{} }
    else{ try{ [IO.File]::Open($i.FullName,'Open','Read','None').Close(); [IO.File]::SetAttributes($i.FullName,'Normal'); [IO.File]::Delete($i.FullName) }catch{} }
  }
}
";

    public static string MontarAdmin(IEnumerable<string> comandos)
    {
        return "$ErrorActionPreference='Stop'\n$falhou=0\n" + Funcoes
            + string.Concat(comandos.Select(c => "try { " + c + " } catch { $falhou=1 }\n")) + "exit $falhou";
    }

    static void ExecutarAdmin(List<string> comandos)
    {
        if (comandos.Count == 0) return;
        var info = new ProcessStartInfo("powershell.exe", Codificar(MontarAdmin(comandos))) { Verb = "runas", UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden };
        using (var p = Process.Start(info)) // recusar o UAC lança Win32Exception, mostrada na tela
        {
            p.WaitForExit();
            if (p.ExitCode != 0) throw new Exception("O Windows recusou alguma mudança. Confira o status na lista.");
        }
    }

    static object LerMaquina(string chave, string valor)
    {
        using (var k = Registry.LocalMachine.OpenSubKey(chave)) return k == null ? null : k.GetValue(valor);
    }

    // Cada política é "chave|valor|dado"; um quarto campo é a versão mínima do Windows, conforme os ADMX, e as que não valem aqui ficam de fora.
    // Desativar grava; reativar remove, voltando ao padrão do Windows.
    public static Item Politica(string nome, string ganho, string impacto, params string[] politicas)
    {
        var p = politicas.Select(x => x.Split('|')).Where(x => x.Length < 4 || Build >= int.Parse(x[3])).ToList();
        bool aplicada = p.All(x => int.Parse(x[2]).Equals(LerMaquina(x[0], x[1])));
        return new Item
        {
            Nome = nome, Detalhe = ganho, Extra = impacto, Status = aplicada ? "Desativado" : "Ativo", Valores = p,
            Desligar = string.Join("; ", p.Select(x => "GravarPol '" + x[0] + "' '" + x[1] + "' " + x[2])),
            Ligar = string.Join("; ", p.Select(x => "RemoverPol '" + x[0] + "' '" + x[1] + "'"))
        };
    }

    // ---------- Conferência das políticas ----------

    // Função do próprio Windows que devolve o valor em vigor de uma política.
    // shortcut: não é documentada e não olha a edição do Windows; se sumir, a política aparece como "Gravado", sem confirmação.
    [DllImport("policymanager.dll", CharSet = CharSet.Unicode)]
    static extern int PolicyManager_GetPolicyInt(string area, string politica, out int valor);

    // Valor no registro -> política que a função acima lê. Só as que, sem o registro, teriam outro valor: nelas a resposta prova que ele foi lido.
    static readonly Dictionary<string, string> Leituras = new Dictionary<string, string> {
        { "LimitDiagnosticLogCollection", "System|LimitDiagnosticLogCollection" }, { "DisableOneSettingsDownloads", "System|DisableOneSettingsDownloads" },
        { "AllowSpeechModelUpdate", "Speech|AllowSpeechModelUpdate" }, { "DisableGraphRecentItems", "FileExplorer|DisableGraphRecentItems" },
        { "AllowCortana", "Experience|AllowCortana" }, { "AllowCloudSearch", "Search|AllowCloudSearch" },
        { "EnableDynamicContentInWSB", "Search|AllowSearchHighlights" }, { "AllowSearchToUseLocation", "Search|AllowSearchToUseLocation" },
        { "LetAppsRunInBackground", "Privacy|LetAppsRunInBackground" }, { "DisabledByGroupPolicy", "Privacy|DisableAdvertisingId" },
        { "EnableActivityFeed", "Privacy|EnableActivityFeed" }, { "PublishUserActivities", "Privacy|PublishUserActivities" }, { "AllowCrossDeviceClipboard", "Privacy|AllowCrossDeviceClipboard" },
    };

    // A documentação da Microsoft exclui o Home e o Pro destas.
    static readonly string[] SoEmpresa = { "DisableSoftLanding", "DisableWindowsConsumerFeatures", "DisableCloudOptimizedContent", "DisableConsumerAccountStateContent" };

    static int? EmVigor(string valor)
    {
        string leitura;
        if (!Leituras.TryGetValue(valor, out leitura)) return null;
        var l = leitura.Split('|');
        int v;
        try { return PolicyManager_GetPolicyInt(l[0], l[1], out v) == 0 ? v : (int?)null; }
        catch (DllNotFoundException) { return null; }
        catch (EntryPointNotFoundException) { return null; }
    }

    // O que o Windows Update diz de si mesmo: true se segue automático, null se não respondeu.
    static bool? UpdateAutomatico()
    {
        if (ServicoAtivo("wuauserv") == false) return false; // desligado na Zona de risco
        try
        {
            dynamic update = Activator.CreateInstance(Type.GetTypeFromProgID("Microsoft.Update.AutoUpdate"));
            return (int)update.Settings.NotificationLevel != 1; // 1 = atualizações automáticas desligadas
        }
        catch (Exception) { return null; }
    }

    // Preenche Status, Aviso e Exame. Qualquer Status diferente de "Ativo" quer dizer que está no registro e pode ser removido.
    public static void Examinar(Item i, string edicao, Func<string[], object> registro, Func<string, int?> emVigor, Func<bool?> updateAutomatico)
    {
        Func<string, bool> tem = v => i.Valores.Any(x => x[1] == v);
        int gravados = i.Valores.Count(x => int.Parse(x[2]).Equals(registro(x)));
        bool home = edicao.StartsWith("Core"), empresa = Regex.IsMatch(edicao, "Enterprise|Education");
        bool soEmpresa = !empresa && SoEmpresa.Any(tem), edge = i.Valores.Any(x => x[0].EndsWith(@"\Microsoft\Edge")), update = i.Valores.Any(x => x[0].Contains("WindowsUpdate"));
        string limite = soEmpresa ? "⚠ Só vale no Enterprise/Education" : tem("AllowTelemetry") && !empresa ? "⚠ Reduz, mas não zera"
            : home && update ? "⚠ O Home costuma ignorar" : home && !edge ? "⚠ Sem garantia no Home" : "";
        var lidos = i.Valores.Where(x => emVigor(x[1]) != null).ToList();
        bool? automatico = gravados == i.Valores.Count && tem("NoAutoUpdate") ? updateAutomatico() : null;
        string explicacao;

        if (gravados < i.Valores.Count)
        {
            i.Status = "Ativo";
            i.Aviso = gravados > 0 ? "⚠ Só " + gravados + " de " + i.Valores.Count + " valores gravados" : limite != "" ? limite : "Compatível";
            explicacao = gravados > 0 ? "Ficou pela metade. Aplique de novo para completar." : "No padrão do Windows.";
        }
        else if (soEmpresa) { i.Status = "Gravado"; i.Aviso = limite; explicacao = "Esta edição do Windows não usa esta política."; }
        else if (tem("AllowTelemetry") && !empresa) { i.Status = "Reduzido"; i.Aviso = limite; explicacao = "Corta os dados opcionais; os obrigatórios continuam."; }
        else if (automatico == true) { i.Status = "Sem efeito"; i.Aviso = "✖ O Windows Update segue ligado"; explicacao = "Continua automático. Reinicie e confira. Se não mudar, use \"Windows Update\" na Zona de risco."; }
        else if (automatico == false) { i.Status = "Desativado"; i.Aviso = "✔ Confirmado no Windows Update"; explicacao = "Não está mais automático."; }
        else if (lidos.Any(x => emVigor(x[1]) != int.Parse(x[2]))) { i.Status = "Gravado"; i.Aviso = "⚠ O Windows ainda não leu"; explicacao = "Reinicie o PC para valer."; }
        else if (lidos.Count > 0) { i.Status = "Desativado"; i.Aviso = home ? "✔ Em vigor, sem garantia" : "✔ Em vigor no Windows"; explicacao = "Está em vigor." + (home ? " No Home, sem garantia total." : ""); }
        else if (edge) { i.Status = "Gravado"; i.Aviso = "O Edge lê ao abrir"; explicacao = "Para confirmar, abra edge://policy no Edge."; }
        else { i.Status = "Gravado"; i.Aviso = limite != "" ? limite : "Sem como conferir"; explicacao = "O Windows não tem como confirmar o efeito." + (limite != "" ? " No Home, sem garantia." : ""); }

        i.Exame = i.Nome + ": " + i.Status + ". " + explicacao + "\r\nRisco: " + i.Extra + "\r\nRegistro (HKEY_LOCAL_MACHINE):\r\n" + string.Join("\r\n", i.Valores.Select(x =>
        {
            int? vigor = emVigor(x[1]);
            return "• " + x[0] + @"\" + x[1] + ": " + (registro(x) ?? "ausente") + " (para desativar: " + x[2] + ")" + (vigor == null ? "" : "; em vigor: " + vigor);
        }));
    }

    // Texto do quadro de baixo quando nenhuma linha está selecionada.
    public static string ResumoPoliticas(List<Item> itens)
    {
        Func<string, int> n = s => itens.Count(i => i.Status == s);
        return EsteWindows + ": " + n("Desativado") + " desativadas, " + n("Reduzido") + " reduzidas, " + n("Gravado") + " gravadas, " + n("Sem efeito") + " sem efeito e " + n("Ativo") + " ativas.\r\n"
            + "• Desativado: confirmado pelo Windows\r\n• Reduzido: corta só uma parte\r\n• Gravado: aplicado, sem confirmação\r\n• Sem efeito: o Windows ignorou";
    }

    // ---------- Políticas ----------
    // Lista do vídeo https://youtu.be/kQM-iv7TQz0 e outras pedidas depois; valores conferidos nos ADMX do Windows e na documentação da Microsoft.

    public static List<Item> PoliticasET()
    {
        const string w = @"SOFTWARE\Policies\Microsoft\Windows\", edge = @"SOFTWARE\Policies\Microsoft\Edge|", edgeAntigo = @"SOFTWARE\Policies\Microsoft\MicrosoftEdge\";
        const string dados = w + "DataCollection|", compat = w + "AppCompat|", nuvem = w + "CloudContent|", busca = w + "Windows Search|", sistema = w + "System|",
            local = w + "LocationAndSensors|", erros = w + "Windows Error Reporting|", update = w + "WindowsUpdate";
        var itens = new List<Item> {
            Politica("Coleta de dados", "Menos registros criados e enviados", "Suporte da Microsoft terá menos dados",
                dados + "AllowCommercialDataPipeline|0", dados + "LimitDiagnosticLogCollection|1|22000", dados + "DisableOneSettingsDownloads|1|22000"),
            Politica("Dados de diagnóstico", "Menos coleta em segundo plano", "Baixo",
                dados + "AllowTelemetry|0"),
            Politica("Telemetria de aplicativos", "Menos disco e CPU em tarefas ocultas", "Quase nenhum",
                compat + "AITEnable|0"),
            Politica("Coletor de inventário", "Menos leitura de disco para listar programas", "Menos avisos de programa incompatível",
                compat + "DisableInventory|1"),
            Politica("Gravador de Passos", "Privacidade; ganho mínimo", "Sem gravação de passos para o suporte",
                compat + "DisableUAR|1"),
            Politica("Compatibilidade com programas antigos", "Programas abrem um pouco mais rápido", "Programas e jogos antigos podem parar de abrir",
                compat + "DisableEngine|1", compat + "DisablePCA|1", compat + "SbEnable|0"),
            Politica("Conteúdo otimizado da nuvem", "Menos downloads de sugestões", "Quase nenhum",
                nuvem + "DisableCloudOptimizedContent|1|18363"),
            Politica("Conteúdo do estado da conta", "Menos avisos sobre a conta Microsoft", "Pode perder avisos da conta",
                nuvem + "DisableConsumerAccountStateContent|1|18363"),
            Politica("Dicas do Windows", "Menos avisos na tela", "Nenhum",
                nuvem + "DisableSoftLanding|1"),
            Politica("Experiências do consumidor Microsoft", "Menos apps sugeridos instalados sozinhos", "Baixo",
                nuvem + "DisableWindowsConsumerFeatures|1", nuvem + "DisableCopilotPinScreen|1|22000"),
            Politica("Atualização automática de dados de fala", "Menos downloads", "Reconhecimento de voz fica desatualizado",
                @"SOFTWARE\Policies\Microsoft\Speech|AllowSpeechModelUpdate|0"),
            Politica("Insights da conta, recentes e favoritos", "Explorador mais leve", "Sem recentes da nuvem",
                w + "Explorer|DisableGraphRecentItems|1|22621"),
            Politica("Fornecedor de local do Windows", "Menos uso de rede", "Mapas e clima não acham sua posição",
                local + "DisableWindowsLocationProvider|1"),
            Politica("Local (localização)", "Privacidade e menos serviços ativos", "Sem Localizar dispositivo e fuso automático",
                local + "DisableLocation|1"),
            Politica("Sensores", "Menos serviços ativos", "Notebook: sem brilho e giro automáticos",
                local + "DisableSensors|1"),
            Politica("Loja: download e instalação automáticos", "Menos rede e disco durante o jogo", "Atualize os apps à mão na Loja",
                @"SOFTWARE\Policies\Microsoft\WindowsStore|AutoDownload|2"),
            Politica("Edge: carregar página inicial e nova guia", "Libera RAM", "Nova guia abre um pouco mais devagar",
                edgeAntigo + "TabPreloader|AllowTabPreloading|0", edge + "NewTabPagePrerenderEnabled|0"),
            Politica("Edge: pré-inicialização com o Windows", "Libera RAM", "Edge abre mais devagar e mostra \"gerenciado\"",
                edgeAntigo + "Main|AllowPrelaunch|0", edge + "StartupBoostEnabled|0"),
            Politica("Cortana", "Menos processos em segundo plano", "Sem Cortana (já descontinuada)",
                busca + "AllowCortana|0"),
            Politica("Pesquisa na nuvem", "Pesquisa mais leve e privada", "Não acha arquivos do OneDrive",
                busca + "AllowCloudSearch|0"),
            Politica("Destaques da pesquisa", "Pesquisa sem notícias", "Nenhum",
                busca + "EnableDynamicContentInWSB|0"),
            Politica("Localização na pesquisa e na Cortana", "Privacidade", "Resultados sem relação com a sua cidade",
                busca + "AllowSearchToUseLocation|0"),
            Politica("Detecção de idioma ao indexar", "Um pouco menos de CPU ao indexar", "Busca pior em outros idiomas",
                busca + "AlwaysUseAutoLangDetection|0"),
            Politica("Indexação usando bateria", "Poupa bateria no notebook", "Pesquisa desatualizada fora da tomada",
                busca + "PreventIndexOnBattery|1"),
            Politica("Apps do Windows em segundo plano", "Libera RAM e CPU", "E-mail, alarme e mensagens podem não avisar",
                w + "AppPrivacy|LetAppsRunInBackground|2"),
            Politica("Relatório de erros do Windows", "Menos disco e rede quando algo trava", "Mais difícil saber por que algo travou",
                erros + "Disabled|1"),
            Politica("Log do relatório de erros", "Um pouco menos de disco; ganho mínimo", "Erros não ficam registrados",
                erros + "LoggingDisabled|1"),
            Politica("Sincronizar configurações", "Menos rede em segundo plano", "Preferências não vão para outros PCs",
                w + "SettingSync|DisableSettingSync|2", w + "SettingSync|DisableSettingSyncUserOverride|1"),
            Politica("Atualizações automáticas (Windows Update)", "Sem downloads nem reinício fora de hora", "ALTO: sem correções; atualize à mão",
                update + @"\AU|NoAutoUpdate|1"),
            // Nível 1: esconde os avisos, menos o de reinício, para ninguém perder trabalho aberto.
            Politica("Notificações de atualização", "Menos avisos na tela", "Só avisa para reiniciar",
                update + "|SetUpdateNotificationLevel|1", update + "|UpdateNotificationLevel|1"),
            Politica("Histórico de documentos recentes", "Privacidade; ganho mínimo", "Sem lista de arquivos recentes",
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\Explorer|NoRecentDocsHistory|1"),
            Politica("ID de anúncio", "Privacidade", "Nenhum",
                w + "AdvertisingInfo|DisabledByGroupPolicy|1"),
            Politica("Histórico de atividades e área de transferência", "Menos rede em segundo plano", "Sem copiar e colar entre aparelhos",
                sistema + "EnableActivityFeed|0", sistema + "PublishUserActivities|0", sistema + "AllowCrossDeviceClipboard|0"),
        };
        itens.RemoveAll(i => i.Desligar == ""); // nenhuma das políticas do item existe nesta versão do Windows
        foreach (var i in itens) Examinar(i, Edicao, x => LerMaquina(x[0], x[1]), EmVigor, UpdateAutomatico);
        return itens;
    }

    // ---------- Efeitos visuais ----------

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool SystemParametersInfo(uint acao, uint p, ref int valor, uint aviso);
    [DllImport("user32.dll", SetLastError = true)]
    static extern bool SystemParametersInfo(uint acao, uint p, IntPtr valor, uint aviso);

    static Item Animacoes()
    {
        int ligado = 1;
        SystemParametersInfo(0x1042, 0, ref ligado, 0); // SPI_GETCLIENTAREAANIMATION
        return new Item
        {
            Nome = "Animações das janelas", Detalhe = "Windows parece mais ágil", Status = ligado != 0 ? "Ativo" : "Desativado",
            Direto = ativar => SystemParametersInfo(0x1043, 0, (IntPtr)(ativar ? 1 : 0), 3) // grava e avisa os programas
        };
    }

    static Item Hibernacao()
    {
        const string energia = @"SYSTEM\CurrentControlSet\Control\Power";
        object valor = LerMaquina(energia, "HibernateEnabled") ?? LerMaquina(energia, "HibernateEnabledDefault");
        const string conferir = "; if($LASTEXITCODE){ throw 'powercfg' }";
        return new Item
        {
            Nome = "Hibernação", Status = 1.Equals(valor) ? "Ativo" : "Desativado",
            Detalhe = "Libera vários GB de disco", Extra = "Sem hibernar nem inicialização rápida",
            Desligar = "powercfg.exe /hibernate off" + conferir, Ligar = "powercfg.exe /hibernate on" + conferir
        };
    }

    // ---------- Limpeza ----------

    static long Tamanho(string pasta)
    {
        long total = 0;
        try
        {
            var d = new DirectoryInfo(pasta);
            if (!d.Exists || (d.Attributes & FileAttributes.ReparsePoint) != 0) return 0;
            foreach (var f in d.GetFiles()) total += f.Length;
            foreach (var s in d.GetDirectories()) total += Tamanho(s.FullName);
        }
        catch (UnauthorizedAccessException) { }
        catch (IOException) { }
        return total;
    }

    // O PowerShell também aceita aspas curvas; nomes vindos do registro não podem virar comando.
    public static string Aspas(string s) { return "'" + Regex.Replace(s, "['‘’‚‛]", "$0$0") + "'"; }

    static Item Pastas(string nome, string obs, string programa, IEnumerable<string> pastas)
    {
        var lista = pastas.Where(Directory.Exists).ToList();
        return new Item
        {
            Nome = nome, Detalhe = obs, Programa = programa,
            Status = (lista.Sum(p => Tamanho(p)) >> 20) + " MB",
            Comando = LimparPastas(lista)
        };
    }

    static Item CacheNavegador(string nome, string programa, string dados)
    {
        var pastas = new List<string>();
        if (Directory.Exists(dados))
            foreach (var perfil in Directory.GetDirectories(dados))
                foreach (var c in new[] { "Cache", "Code Cache", "GPUCache" }) pastas.Add(Path.Combine(perfil, c));
        return Pastas("Cache do " + nome, "Feche o navegador antes. Senhas e histórico ficam", programa, pastas);
    }

    static string LimparPastas(IEnumerable<string> pastas) { return string.Join("; ", pastas.Select(p => "LimparPasta " + Aspas(p))); }

    static string[] RelatoriosErro()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return new[] { Path.Combine(local, "CrashDumps"), Path.Combine(local, @"Microsoft\Windows\WER") };
    }

    // Sem a variável TEMP, o Windows devolve a pasta do usuário ou a do próprio Windows: essas nunca podem ser esvaziadas.
    public static bool PastaTemporaria(string pasta) { return Regex.IsMatch(pasta, @"^[A-Z]:\\(.+\\)?te?mp(\\|$)", RegexOptions.IgnoreCase); }
    static string[] PastaTemp() { return new[] { Path.GetTempPath() }.Where(PastaTemporaria).ToArray(); }

    public static string TempUsuario() { return LimparPastas(PastaTemp().Concat(RelatoriosErro())); }
    public static string TempWindows() { return LimparPastas(new[] { Path.Combine(PastaWindows, "Temp") }); }

    // Só estas: outras pastas de Windows\Logs servem à recuperação do sistema e à verificação da inicialização.
    // O Visualizador de Eventos fica de fora de propósito, por ser o registro de segurança do computador.
    public static string LogsWindows()
    {
        string logs = Path.Combine(PastaWindows, "Logs");
        string erros = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Microsoft\Windows\WER");
        return LimparPastas(new[] { "CBS", "DISM", "MoSetup", "WindowsUpdate" }.Select(p => Path.Combine(logs, p)).Concat(new[] { "ReportArchive", "ReportQueue" }.Select(p => Path.Combine(erros, p))));
    }

    public static List<Item> Limpeza()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string explorer = Path.Combine(local, @"Microsoft\Windows\Explorer");
        var miniaturas = Directory.Exists(explorer) ? new DirectoryInfo(explorer).GetFiles("*cache_*.db") : new FileInfo[0];
        const string admin = "Pede administrador";
        var itens = new List<Item> {
            Pastas("Temporários do usuário (Temp)", "Apaga tudo, menos arquivos abertos", null, PastaTemp()),
            new Item { Nome = "Temporários do Windows", Status = "?", Detalhe = admin + ". Apaga tudo, menos arquivos abertos", Admin = true, Comando = TempWindows() },
            new Item { Nome = "Logs do Windows", Status = "?", Detalhe = admin + ". Não apaga o Visualizador de Eventos", Admin = true, Comando = LogsWindows() },
            new Item { Nome = "Downloads do Windows Update", Status = (Tamanho(PastaWindows + @"\SoftwareDistribution\Download") >> 20) + " MB", Detalhe = admin + ". Baixa de novo o que estiver pendente", Admin = true,
                Comando = "Stop-Service wuauserv,bits -Force -ErrorAction SilentlyContinue; LimparPasta " + Aspas(PastaWindows + @"\SoftwareDistribution\Download") + "; Start-Service bits -ErrorAction SilentlyContinue" },
            new Item { Nome = "Cache de Otimização de Entrega", Status = "?", Detalhe = admin, Admin = true, Comando = "Delete-DeliveryOptimizationCache -Force" },
            CacheNavegador("Brave", "brave", Path.Combine(local, @"BraveSoftware\Brave-Browser\User Data")),
            CacheNavegador("Edge", "msedge", Path.Combine(local, @"Microsoft\Edge\User Data")),
            CacheNavegador("Chrome", "chrome", Path.Combine(local, @"Google\Chrome\User Data")),
            Pastas("Relatórios de erro", "Só servem para suporte", null, RelatoriosErro()),
            Pastas("Cache gráfico (DirectX)", "Jogos podem engasgar na primeira vez", null, new[] { Path.Combine(local, "D3DSCache") }),
            new Item { Nome = "Cache de miniaturas", Status = (miniaturas.Sum(f => f.Length) >> 20) + " MB", Detalhe = "O Windows recria ao abrir as pastas",
                Comando = "Get-ChildItem -LiteralPath " + Aspas(explorer) + " -Filter *cache_*.db -Force | ForEach-Object { try{[IO.File]::Delete($_.FullName)}catch{} }" },
        };
        return itens.Where(i => i.Comando != "").ToList();
    }

    // Para o ícone perto do relógio. O cache gráfico fica de fora: sem ele, o jogo engasga.
    public static bool CacheOuTemporario(string nome) { return Regex.IsMatch(nome, "^(Temporários|Cache) ") && !nome.StartsWith("Cache gráfico"); }

    static long EspacoLivre()
    {
        return new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)).AvailableFreeSpace;
    }

    public static string Limpar(List<Item> itens)
    {
        var avisos = new List<string>();
        long antes = EspacoLivre();
        var prontos = itens.Where(i => i.Programa == null || Processos(i.Programa).Count == 0).ToList();
        foreach (var i in itens.Except(prontos)) avisos.Add(i.Nome + ": não limpo, feche o navegador primeiro.");
        string saida;
        foreach (var i in prontos.Where(i => !i.Admin))
            try { PowerShell(Funcoes + i.Comando, out saida); } catch (Exception e) { avisos.Add(i.Nome + ": " + e.Message); }
        try { ExecutarAdmin(prontos.Where(i => i.Admin).Select(i => i.Comando).ToList()); }
        catch (Exception e) { avisos.Add(e.Message); }
        avisos.Insert(0, "Espaço liberado: " + (Math.Max(0, EspacoLivre() - antes) >> 20) + " MB");
        return string.Join("\n", avisos);
    }

    // ---------- Zona de risco ----------

    [DllImport("psapi.dll", SetLastError = true)]
    static extern bool EmptyWorkingSet(IntPtr processo);

    // Devolve ao Windows a memória que o próprio Otimizador não está usando.
    public static void Enxugar()
    {
        GC.Collect();
        using (var eu = Process.GetCurrentProcess()) EmptyWorkingSet(eu.Handle);
    }

    static string LimparRam() { return LimparRam(new string[0]); }
    static string LimparRam(string[] jogos)
    {
        string antes = Memoria();
        // Programas de áudio e rede ficam de fora para o som não falhar; o jogo aberto, para não engasgar.
        foreach (var p in Processos(null).Where(p => !Essencial(p.ProcessName) && !jogos.Contains(p.ProcessName))) try { EmptyWorkingSet(p.Handle); } catch { } // processo protegido ou encerrado
        return "Antes: " + antes + "\nDepois: " + Memoria();
    }

    // true só quando dá para ter certeza de que o programa da linha de inicialização não existe mais.
    public static bool ComandoOrfao(string comando)
    {
        var m = Regex.Match(Environment.ExpandEnvironmentVariables(comando ?? ""), "^\\s*(?:\"([^\"]+\\.exe)\"|(\\S.*?\\.exe)(?=\\s|$))", RegexOptions.IgnoreCase);
        string exe = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
        // Só disco local montado: unidade de rede ou removível pode estar apenas desconectada.
        if (!Regex.IsMatch(exe, @"^[A-Za-z]:\\")) return false;
        var disco = new DriveInfo(exe.Substring(0, 1));
        return disco.DriveType == DriveType.Fixed && disco.IsReady && !File.Exists(exe);
    }

    static string LimparRegistro()
    {
        const string explorer = Base + @"\Explorer\";
        var chaves = new[] {
            explorer + "RecentDocs", explorer + "RunMRU", explorer + "TypedPaths",
            explorer + @"ComDlg32\OpenSavePidlMRU", explorer + @"ComDlg32\LastVisitedPidlMRU",
            @"Software\Classes\Local Settings\Software\Microsoft\Windows\Shell\MuiCache",
            @"Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Compatibility Assistant\Store",
        };
        string pasta = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Otimizador", "registro-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        Directory.CreateDirectory(pasta);
        int copia = 0, limpas = 0, orfaos = 0;
        Func<string, bool> salvar = chave =>
        {
            string saida;
            return Executar("reg.exe", "export \"HKCU\\" + chave + "\" \"" + Path.Combine(pasta, ++copia + ".reg") + "\" /y", out saida) == 0;
        };
        foreach (var chave in chaves)
        {
            using (var k = Registry.CurrentUser.OpenSubKey(chave)) if (k == null) continue;
            if (!salvar(chave)) continue; // sem cópia, não apaga
            Registry.CurrentUser.DeleteSubKeyTree(chave, false);
            limpas++;
        }
        using (var run = Registry.CurrentUser.OpenSubKey(Base + @"\Run", true))
        {
            var mortos = run == null ? new List<string>() : run.GetValueNames().Where(n => ComandoOrfao(run.GetValue(n) as string)).ToList();
            if (mortos.Count > 0 && salvar(Base + @"\Run")) foreach (var n in mortos) { run.DeleteValue(n); orfaos++; }
        }
        return "Registro: " + limpas + " históricos limpos e " + orfaos + " programas inexistentes removidos da inicialização.\nPara desfazer, abra os arquivos .reg em " + pasta;
    }

    static string Abrir(string endereco, string mensagem) { Process.Start(endereco); return mensagem; }

    static List<Item> Antivirus()
    {
        string saida;
        const string ganho = "Menos CPU e disco", impacto = "PC sem proteção contra vírus";
        PowerShell("$m=$null; try{$m=Get-MpComputerStatus}catch{}; Get-CimInstance -Namespace root/SecurityCenter2 -ClassName AntiVirusProduct | ForEach-Object { "
            + "$d=$_.pathToSignedProductExe -like 'windowsdefender*'; if($d -and $m){$a=$m.RealTimeProtectionEnabled}else{$a=[bool]($_.productState -band 0x1000)}; "
            + "$_.displayName+'|'+[bool]$a+'|'+[bool]$d+'|'+[bool]($d -and $m.IsTamperProtected) }", out saida);
        var itens = new List<Item>();
        foreach (var c in saida.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(l => l.Split('|')).Where(c => c.Length == 4))
        {
            var i = new Item { Nome = "Antivírus: " + c[0], Status = c[1] == "True" ? "Ativo" : "Desativado", Detalhe = ganho, Extra = impacto };
            if (c[2] != "True") // outro antivírus só pode ser desligado pelo próprio programa
                i.Acao = () => Abrir("windowsdefender://providers", c[0] + ": ligue ou desligue pela janela que abriu.");
            else if (i.Ativo && c[3] == "True") // a trava do Windows existe para programas não desligarem o antivírus
                i.Acao = () => Abrir("windowsdefender://threatsettings", "Só você pode mudar esta proteção: use \"Proteção em tempo real\" na janela que abriu.");
            else
            {
                i.Desligar = "Set-MpPreference -DisableRealtimeMonitoring $true";
                i.Ligar = "Set-MpPreference -DisableRealtimeMonitoring $false";
            }
            itens.Add(i);
        }
        return itens;
    }

    public static List<Item> Risco()
    {
        const string au = @"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate\AU";
        var paginas = LerMaquina(@"SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management", "PagingFiles") as string[];
        var itens = new List<Item> {
            new Item { Nome = "Limpar RAM", Status = "Ação única", Detalhe = "Libera RAM por alguns minutos", Extra = "Programas engasgam um pouco", Acao = LimparRam },
            new Item { Nome = "Limpar registro", Status = "Ação única", Detalhe = "Quase nenhum", Extra = "Perde listas de recentes; cópia em Documentos", Acao = LimparRegistro },
        };
        try { itens.AddRange(Antivirus()); }
        catch (Exception e) { itens.Add(new Item { Nome = "Antivírus", Status = "Não lido", Detalhe = e.Message, Acao = () => Abrir("windowsdefender://", "Use a janela da Segurança do Windows que abriu.") }); }

        var update = Politica("Windows Update", "Sem downloads nem reinício fora de hora", "Sem correções de segurança; a Loja pode parar", au + "|NoAutoUpdate|1");
        // Pelo serviço, porque a aba Políticas grava a mesma política sem parar o serviço.
        update.Status = ServicoAtivo("wuauserv") == false ? "Desativado" : "Ativo";
        update.Desligar += "; Set-Service wuauserv -StartupType Disabled; Set-Service UsoSvc -StartupType Disabled; Stop-Service UsoSvc,wuauserv -Force";
        update.Ligar += "; Set-Service wuauserv -StartupType Manual; Set-Service UsoSvc -StartupType Automatic; Start-Service UsoSvc";
        itens.Add(update);

        itens.Add(new Item
        {
            Nome = "Paginação (memória virtual)", Status = paginas != null && paginas.Any(p => p.Trim() != "") ? "Ativo" : "Desativado", Reiniciar = true,
            Detalhe = "Libera alguns GB de disco", Extra = "Programas fecham sozinhos se a RAM acabar",
            Desligar = "Get-CimInstance Win32_ComputerSystem | Set-CimInstance -Property @{AutomaticManagedPagefile=$false}; Get-CimInstance Win32_PageFileSetting | Remove-CimInstance",
            Ligar = "Get-CimInstance Win32_ComputerSystem | Set-CimInstance -Property @{AutomaticManagedPagefile=$true}"
        });
        // shortcut: o status só muda após reiniciar, porque ler a configuração (Get-MMAgent) exige administrador.
        itens.Add(new Item
        {
            Nome = "Compressão de memória", Status = Process.GetProcessesByName("Memory Compression").Length > 0 ? "Ativo" : "Desativado", Reiniciar = true,
            Detalhe = "Um pouco menos de CPU", Extra = "Usa mais RAM; pior com 16 GB ou menos",
            Desligar = "Disable-MMAgent -MemoryCompression", Ligar = "Enable-MMAgent -MemoryCompression"
        });
        itens.Add(IntegridadeMemoria());
        return itens;
    }

    static Item IntegridadeMemoria()
    {
        const string chave = @"SYSTEM\CurrentControlSet\Control\DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity";
        var i = Politica("Integridade de memória", "Pode melhorar um pouco os jogos", "Menos proteção contra vírus avançados", chave + "|Enabled|0");
        i.Ligar = "GravarPol '" + chave + "' 'Enabled' 1";
        // Só está ligada se o Windows gravou 1; em muitos PCs ela vem desligada.
        i.Status = 1.Equals(LerMaquina(chave, "Enabled")) ? "Ativo" : "Desativado";
        i.Reiniciar = true;
        if (LerMaquina(@"SOFTWARE\Policies\Microsoft\Windows\DeviceGuard", "HypervisorEnforcedCodeIntegrity") != null)
            i.Acao = () => "Integridade de memória: definida por política da empresa. Só a TI pode mudar.";
        return i;
    }

    // Limpar RAM e abrir a tela do antivírus não mudam nada que um ponto de restauração desfaça.
    public static bool PrecisaPonto(Item i) { return i.Acao == null || i.Nome == "Limpar registro"; }

    public static string ExecutarRisco(List<Item> itens)
    {
        var mensagens = itens.Where(i => i.Acao != null).Select(i => i.Acao()).ToList();
        var trocas = itens.Where(i => i.Acao == null).ToList();
        InverterRecursos(trocas);
        if (trocas.Any(i => i.Reiniciar)) mensagens.Add("Reinicie o PC para concluir.");
        var iguais = trocas.Where(i => !i.Reiniciar).ToList();
        if (iguais.Count > 0) mensagens.Add(Conferir(iguais, Risco()));
        return string.Join("\n\n", mensagens.Where(m => m != ""));
    }
}

// Tela do modo jogo: troca a resolução enquanto o jogo está aberto e estica a janela dele até a tela cheia.
// A troca é temporária: reiniciar o PC sempre traz a resolução original.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows.Forms;

static partial class Sistema
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int ChangeDisplaySettingsExW(string monitor, byte[] devmode, IntPtr janela, int opcoes, IntPtr extra);
    [DllImport("user32.dll")]
    static extern bool GetWindowRect(IntPtr janela, out Rectangle area); // Width e Height trazem a direita e a base
    [DllImport("user32.dll")]
    static extern IntPtr GetWindow(IntPtr janela, int qual);
    [DllImport("user32.dll")]
    static extern int GetWindowLongW(IntPtr janela, int campo);
    [DllImport("user32.dll")]
    static extern int SetWindowLongW(IntPtr janela, int campo, int valor);
    [DllImport("user32.dll")]
    static extern bool SetWindowPos(IntPtr janela, IntPtr depois, int x, int y, int largura, int altura, int opcoes);

    // ---------- Resolução ----------

    const string Original = "resolucao.txt"; // monitor e modo de antes; existe só enquanto a resolução está trocada

    // DEVMODEW: cores em 168, largura em 172, altura em 176, opções em 180, frequência em 184.
    static string NomeModo(byte[] m) { return BitConverter.ToInt32(m, 172) + " x " + BitConverter.ToInt32(m, 176) + ", " + BitConverter.ToInt32(m, 184) + " Hz"; }

    static byte[] LerModo(string monitor, int qual)
    {
        var m = new byte[220];
        m[68] = 220;
        return EnumDisplaySettingsW(monitor, qual, m) ? m : null;
    }

    static List<byte[]> Modos(string monitor)
    {
        var lista = new List<byte[]>();
        byte[] m;
        for (int i = 0; (m = LerModo(monitor, i)) != null; i++) lista.Add(m);
        return lista;
    }

    // As que o monitor principal aceita, da maior para a menor, cada uma na maior frequência.
    public static List<string> Resolucoes()
    {
        return Modos(Screen.PrimaryScreen.DeviceName)
            .Where(m => BitConverter.ToInt32(m, 168) == 32 && (BitConverter.ToInt32(m, 180) & 2) == 0 && BitConverter.ToInt32(m, 172) >= 800 && BitConverter.ToInt32(m, 176) >= 600) // 2 = entrelaçado
            .GroupBy(m => new { L = BitConverter.ToInt32(m, 172), A = BitConverter.ToInt32(m, 176) })
            .OrderByDescending(g => g.Key.L).ThenByDescending(g => g.Key.A)
            .Select(g => NomeModo(g.OrderByDescending(m => BitConverter.ToInt32(m, 184)).First())).ToList();
    }

    // null se trocou ou se não havia o que trocar; senão, o aviso. "testar": só pergunta ao Windows se aceitaria.
    public static string MudarResolucao(string modo, bool testar = false)
    {
        if (modo == "") return null;
        string monitor = Screen.PrimaryScreen.DeviceName, falha = "A resolução " + modo + " não foi aceita. O jogo abriu na atual.";
        var m = Modos(monitor).FirstOrDefault(x => NomeModo(x) == modo && BitConverter.ToInt32(x, 168) == 32);
        if (m == null) return falha;
        if (testar) return ChangeDisplaySettingsExW(monitor, m, IntPtr.Zero, 2, IntPtr.Zero) == 0 ? null : falha;
        string atual = NomeModo(LerModo(monitor, -1));
        if (atual == modo) return null;
        if (!File.Exists(Dados(Original))) SalvarLinhas(Original, new[] { monitor, atual }); // reaberto pelo vigia, vale a primeira
        if (ChangeDisplaySettingsExW(monitor, m, IntPtr.Zero, 4, IntPtr.Zero) == 0) return null; // 4 = temporária
        RestaurarResolucao();
        return falha;
    }

    public static void RestaurarResolucao()
    {
        var salvo = LerLinhas(Original);
        if (salvo.Length < 2) return;
        ChangeDisplaySettingsExW(salvo[0], null, IntPtr.Zero, 0, IntPtr.Zero); // volta à que o Windows tem guardada
        var agora = LerModo(salvo[0], -1);
        if (agora != null && NomeModo(agora) != salvo[1]) // a de antes também era temporária
        {
            var m = Modos(salvo[0]).FirstOrDefault(x => NomeModo(x) == salvo[1] && BitConverter.ToInt32(x, 168) == 32);
            if (m != null) ChangeDisplaySettingsExW(salvo[0], m, IntPtr.Zero, 4, IntPtr.Zero);
        }
        Apagar(Original);
    }

    // ---------- Tela cheia ----------

    // Abrem antes do jogo e ficariam estranhos esticados.
    const string Lancadores = @"launcher|^steam|^Epic|^Battle\.net|^Riot|^upc$|^Ubisoft|^Uplay|^EADesktop|^EABackground|^Origin|^GalaxyClient|^Rockstar|^XboxPcApp|^GameBar", Navegadores = "^(chrome|msedge|brave|firefox|opera)$";

    static readonly Dictionary<IntPtr, int> tentativas = new Dictionary<IntPtr, int>();
    static readonly Dictionary<IntPtr, int[]> janelasMudadas = new Dictionary<IntPtr, int[]>(); // estilo, x, y, largura e altura de antes
    static IntPtr vista;

    static string JogoAberto { get { return LerLinhas("modojogo.txt").FirstOrDefault() ?? ""; } }

    // Enquanto a janela do jogo não foi resolvida, vale olhar mais vezes.
    public static bool TelaPendente { get { return tentativas.Count == 0 && TelaDoJogo(JogoAberto).EndsWith("|cheia"); } }

    public static bool Encheu(IntPtr janela, Rectangle tela)
    {
        Rectangle r;
        return GetWindowRect(janela, out r) && r.X <= tela.Left && r.Y <= tela.Top && r.Width >= tela.Right && r.Height >= tela.Bottom && (GetWindowLongW(janela, -16) & 0xC00000) != 0xC00000; // sem barra de título
    }

    public static void Encher(IntPtr janela, Rectangle tela)
    {
        Rectangle r;
        GetWindowRect(janela, out r);
        int estilo = GetWindowLongW(janela, -16);
        if (!janelasMudadas.ContainsKey(janela)) janelasMudadas[janela] = new[] { estilo, r.X, r.Y, r.Width - r.X, r.Height - r.Y };
        SetWindowLongW(janela, -16, estilo & ~0x1C40000); // tira a barra de título, as bordas e o "maximizada"
        SetWindowPos(janela, IntPtr.Zero, tela.X, tela.Y, tela.Width, tela.Height, 0x4220); // refaz a moldura, sem esperar pelo jogo
    }

    static void Devolver(IntPtr janela)
    {
        int[] a;
        if (!janelasMudadas.TryGetValue(janela, out a)) return;
        SetWindowLongW(janela, -16, a[0]);
        SetWindowPos(janela, IntPtr.Zero, a[1], a[2], a[3], a[4], 0x4220);
        janelasMudadas.Remove(janela);
    }

    public static void DevolverJanelas()
    {
        foreach (var j in janelasMudadas.Keys.ToList()) Devolver(j);
        tentativas.Clear();
        vista = IntPtr.Zero;
    }

    // Chamado de tempos em tempos no modo jogo. Só mexe no programa que ganhou prioridade de jogo; desiste depois de três tentativas.
    public static void EncherTela()
    {
        string arquivo = JogoAberto;
        if (!TelaDoJogo(arquivo).EndsWith("|cheia")) return;
        int id, n;
        IntPtr janela = GetForegroundWindow();
        if (GetWindowThreadProcessId(janela, out id) == 0 || GetWindow(janela, 4) != IntPtr.Zero) return; // 4 = tem dona: é uma caixa de diálogo
        var c = LerLinhas(Prioridades).Select(l => l.Split('|')).FirstOrDefault(x => x.Length == 6 && x[0] == id.ToString() && x[4] == "jogo");
        if (c == null || Regex.IsMatch(c[5], Lancadores + "|" + Navegadores, RegexOptions.IgnoreCase) && !c[5].Equals(Path.GetFileNameWithoutExtension(arquivo), StringComparison.OrdinalIgnoreCase)) return;
        if (janela != vista) { vista = janela; return; } // na próxima volta, com a janela já assentada
        tentativas.TryGetValue(janela, out n);
        if (n > 3) return;
        var tela = Screen.FromHandle(janela).Bounds;
        Rectangle r;
        if (Encheu(janela, tela)) { tentativas[janela] = 4; return; }
        if (!GetWindowRect(janela, out r) || r.Width - r.X < 640 || r.Height - r.Y < 480) return; // tela de abertura
        tentativas[janela] = n + 1;
        if (n < 3) Encher(janela, tela); else Devolver(janela); // o jogo não permite
    }
}

// Tela do modo jogo: troca a resolução enquanto o jogo está aberto e estica a janela dele até a tela cheia.
// A troca é temporária: reiniciar o PC sempre traz a resolução original.
// No fim, o botão que fica por cima do jogo para encerrar o turbo.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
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

    // ---------- Ícone do app ou jogo ----------

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct InfoArquivo
    {
        public IntPtr Icone;
        public int Indice, Atributos;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Nome;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string Tipo;
    }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr SHGetFileInfoW(string arquivo, int atributos, ref InfoArquivo info, int tamanho, int opcoes);
    [DllImport("shell32.dll")]
    static extern int SHGetImageList(int tamanho, ref Guid id, out IntPtr lista);
    [DllImport("comctl32.dll")]
    static extern IntPtr ImageList_GetIcon(IntPtr lista, int indice, int opcoes);
    [DllImport("user32.dll")]
    static extern bool DestroyIcon(IntPtr icone);

    // O mesmo ícone grande que o Windows mostra, também para atalhos e jogos da Steam. Arquivo que sumiu recebe o ícone comum de programa.
    public static Image Icone(string arquivo)
    {
        var info = new InfoArquivo();
        var id = new Guid("46EB5926-582E-4017-9FDF-E8998DAA0950"); // IImageList
        IntPtr lista, icone;
        bool existe = File.Exists(arquivo);
        SHGetFileInfoW(existe ? arquivo : ".exe", 0x80, ref info, Marshal.SizeOf(info), existe ? 0x4000 : 0x4010); // 0x4000 = posição na lista do Windows; 0x10 = só pelo tipo
        if (SHGetImageList(2, ref id, out lista) != 0) return SystemIcons.Application.ToBitmap(); // 2 = 48 pontos
        icone = ImageList_GetIcon(lista, info.Indice & 0xFFFFFF, 1);
        Marshal.Release(lista);
        if (icone == IntPtr.Zero) return SystemIcons.Application.ToBitmap();
        try { using (var i = Icon.FromHandle(icone)) return i.ToBitmap(); }
        finally { DestroyIcon(icone); }
    }

    // ---------- Resolução ----------

    const string Original = "resolucao.txt"; // monitor e modo de antes; existe só enquanto a resolução está trocada

    // DEVMODEW: cores em 168, largura em 172, altura em 176, opções em 180, frequência em 184.
    static string NomeModo(byte[] m) { return BitConverter.ToInt32(m, 172) + " x " + BitConverter.ToInt32(m, 176) + ", " + BitConverter.ToInt32(m, 184) + " Hz"; }

    static string Tamanho(byte[] m) { return BitConverter.ToInt32(m, 172) + " x " + BitConverter.ToInt32(m, 176); }
    static bool Comum(byte[] m) { return BitConverter.ToInt32(m, 168) == 32 && (BitConverter.ToInt32(m, 180) & 2) == 0; } // 2 = entrelaçado

    // A resolução pedida nos Hz mais próximos dos que o Windows já usa, e não na maior frequência do monitor. null se ele não tem essa resolução.
    public static byte[] ComHz(IEnumerable<byte[]> modos, string tamanho, int hz)
    {
        return modos.Where(m => Comum(m) && Tamanho(m) == tamanho).OrderBy(m => Math.Abs(BitConverter.ToInt32(m, 184) - hz)).ThenBy(m => BitConverter.ToInt32(m, 184)).FirstOrDefault();
    }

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

    // As que o monitor principal aceita, da maior para a menor.
    public static List<string> Resolucoes()
    {
        return Modos(Screen.PrimaryScreen.DeviceName)
            .Where(m => Comum(m) && BitConverter.ToInt32(m, 172) >= 800 && BitConverter.ToInt32(m, 176) >= 600)
            .OrderByDescending(m => BitConverter.ToInt32(m, 172)).ThenByDescending(m => BitConverter.ToInt32(m, 176)).Select(Tamanho).Distinct().ToList();
    }

    // null se trocou ou se não havia o que trocar; senão, o aviso. "testar": só pergunta ao Windows se aceitaria.
    public static string MudarResolucao(string modo, bool testar = false)
    {
        if (modo == "") return null;
        string monitor = Screen.PrimaryScreen.DeviceName, falha = "A resolução " + modo + " não foi aceita. O jogo abriu na atual.";
        var antes = LerModo(monitor, -1);
        var salvo = LerLinhas(Original);
        // Reaberto pelo vigia, valem os Hz de antes do jogo, e não os que o Windows pôs ao desfazer a troca.
        var hz = Regex.Match(salvo.Length == 2 && salvo[0] == monitor ? salvo[1] : NomeModo(antes), @"(\d+) Hz$");
        var m = ComHz(Modos(monitor), modo, int.Parse(hz.Success ? hz.Groups[1].Value : "60"));
        if (m == null) return falha;
        if (testar) return ChangeDisplaySettingsExW(monitor, m, IntPtr.Zero, 2, IntPtr.Zero) == 0 ? null : falha;
        string atual = NomeModo(antes);
        if (Tamanho(antes) == modo) return null;
        if (salvo.Length != 2) SalvarLinhas(Original, new[] { monitor, atual }); // reaberto pelo vigia, vale a primeira
        if (ChangeDisplaySettingsExW(monitor, m, IntPtr.Zero, 4, IntPtr.Zero) == 0) return null; // 4 = temporária
        RestaurarResolucao();
        return falha;
    }

    public static void RestaurarResolucao()
    {
        if (!File.Exists(Dados(Original))) return;
        var salvo = LerLinhas(Original);
        // Arquivo estragado ou de antes de o PC ser desligado: a troca já se desfez, e a anotação pode não valer mais.
        if (salvo.Length != 2 || File.GetLastWriteTime(Dados(Original)) < EntrouEm) { ChangeDisplaySettingsExW(null, null, IntPtr.Zero, 0, IntPtr.Zero); Apagar(Original); return; }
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

    // Launcher ou navegador não é o jogo, a não ser que seja o próprio programa escolhido.
    public static bool NaoEJogo(string nome, string arquivo)
    {
        return Regex.IsMatch(nome, Lancadores + "|" + Navegadores, RegexOptions.IgnoreCase) && !nome.Equals(Path.GetFileNameWithoutExtension(arquivo), StringComparison.OrdinalIgnoreCase);
    }

    static readonly Dictionary<IntPtr, int> tentativas = new Dictionary<IntPtr, int>();
    static readonly Dictionary<IntPtr, int[]> janelasMudadas = new Dictionary<IntPtr, int[]>(); // estilo, x, y, largura e altura de antes
    static IntPtr vista;

    public static string JogoAberto { get { return LerLinhas("modojogo.txt").FirstOrDefault(CaminhoValido) ?? ""; } }

    // Enquanto a janela do jogo não foi resolvida, vale olhar mais vezes.
    public static bool TelaPendente { get { return tentativas.Count == 0 && TelaDoJogo(JogoAberto).EndsWith("|cheia"); } }

    public static bool Encheu(IntPtr janela, Rectangle tela)
    {
        Rectangle r;
        return GetWindowRect(janela, out r) && r.X <= tela.Left && r.Y <= tela.Top && r.Width >= tela.Right && r.Height >= tela.Bottom && (GetWindowLongW(janela, -16) & 0xC00000) != 0xC00000; // sem barra de título
    }

    [DllImport("user32.dll")]
    static extern IntPtr SendMessageTimeoutW(IntPtr janela, int mensagem, IntPtr w, IntPtr l, int opcoes, int espera, out IntPtr resposta);

    // Mudar a moldura espera pela resposta da janela: com o jogo travado, o Otimizador travaria junto e a área de trabalho não voltaria.
    static bool Responde(IntPtr janela) { IntPtr r; return SendMessageTimeoutW(janela, 0, IntPtr.Zero, IntPtr.Zero, 2, 500, out r) != IntPtr.Zero; } // 2 = desiste na hora se o Windows já sabe que travou

    public static void Encher(IntPtr janela, Rectangle tela)
    {
        if (!Responde(janela)) return;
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
        janelasMudadas.Remove(janela);
        if (!Responde(janela)) return; // travada: fica em tela cheia até ser fechada
        SetWindowLongW(janela, -16, a[0]);
        SetWindowPos(janela, IntPtr.Zero, a[1], a[2], a[3], a[4], 0x4220);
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
        var c = LerLinhas(Prioridades).Select(l => l.Split('|')).FirstOrDefault(x => x.Length == 9 && x[0] == id.ToString() && x[4] == "jogo");
        if (c == null || NaoEJogo(c[5], arquivo)) return;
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

// Botão translúcido preso à borda da tela, por cima do app ou jogo e sem tirar o foco dele.
// Fica quase todo escondido até o mouse chegar. Arrastar muda de lugar; clicar encerra.
class BotaoDesligar : Form
{
    [StructLayout(LayoutKind.Sequential)]
    struct Mistura { public byte Operacao, Opcoes, Opacidade, Formato; }
    [DllImport("user32.dll")]
    static extern bool UpdateLayeredWindow(IntPtr janela, IntPtr tela, ref Point destino, ref Size tamanho, IntPtr origem, ref Point inicio, int cor, ref Mistura mistura, int opcoes);
    [DllImport("user32.dll")]
    static extern bool SetWindowPos(IntPtr janela, IntPtr depois, int x, int y, int largura, int altura, int opcoes);
    [DllImport("gdi32.dll")]
    static extern IntPtr CreateCompatibleDC(IntPtr tela);
    [DllImport("gdi32.dll")]
    static extern IntPtr SelectObject(IntPtr area, IntPtr objeto);
    [DllImport("gdi32.dll")]
    static extern bool DeleteDC(IntPtr area);
    [DllImport("gdi32.dll")]
    static extern bool DeleteObject(IntPtr objeto);

    const string Arquivo = "botao.txt"; // ligado|horizontal|vertical|monitor
    public Action AoClicar;
    public bool Ligado = true;
    PointF lugar = new PointF(1, 0.12f); // de 0 a 1, para valer também se a resolução mudar
    string monitor = "";
    Point apertou;
    bool arrastando, emCima;
    Rectangle inteiro; // onde ele fica com o mouse em cima
    readonly int lado;
    readonly ToolTip dica = new ToolTip { ShowAlways = true };
    readonly Timer saida = new Timer { Interval = 200 };

    public BotaoDesligar()
    {
        FormBorderStyle = FormBorderStyle.None;
        AutoScaleMode = AutoScaleMode.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        Cursor = Cursors.Hand;
        AccessibleName = "Encerrar Modo Turbo";
        AccessibleRole = AccessibleRole.PushButton;
        lado = DeviceDpi * 11 / 24;
        // Pela posição do mouse: o aviso de saída do Windows viria também nos cantos vazios em volta do círculo, e ele piscaria.
        saida.Tick += (s, e) => { if (arrastando || inteiro.Contains(Cursor.Position)) return; saida.Stop(); emCima = false; Pintar(); };
        Disposed += (s, e) => saida.Dispose();
        dica.SetToolTip(this, "Encerrar Modo Turbo\nArraste para mudar de lugar");
        // Um pedido para fechar vindo de outro programa chega a todas as janelas; este some só com a principal.
        FormClosing += (s, e) => e.Cancel = e.CloseReason != CloseReason.WindowsShutDown;
        var salvo = (Sistema.LerLinhas(Arquivo).FirstOrDefault() ?? "").Split('|');
        float x, y;
        if (salvo.Length < 4 || !float.TryParse(salvo[1], NumberStyles.Float, CultureInfo.InvariantCulture, out x) || !float.TryParse(salvo[2], NumberStyles.Float, CultureInfo.InvariantCulture, out y)) return;
        Ligado = salvo[0] != "não";
        lugar = new PointF(Entre(x), Entre(y));
        monitor = salvo[3];
    }

    public void Salvar() { Sistema.SalvarLinhas(Arquivo, new[] { string.Format(CultureInfo.InvariantCulture, "{0}|{1}|{2}|{3}", Ligado ? "sim" : "não", lugar.X, lugar.Y, monitor) }); }

    protected override bool ShowWithoutActivation { get { return true; } }
    protected override CreateParams CreateParams
    {
        // Desenho com transparência, sem ativar, fora do Alt+Tab e sempre por cima.
        get { var p = base.CreateParams; p.ExStyle |= 0x80000 | 0x8000000 | 0x80 | 0x8; return p; }
    }

    static float Entre(float v) { return v >= 0 && v <= 1 ? v : v > 1 ? 1 : 0; }

    // O ponto da borda mais perto do mouse, de 0 a 1.
    public static PointF NaBorda(Point p, Rectangle tela, int lado)
    {
        float x = Entre((p.X - lado / 2f - tela.Left) / (tela.Width - lado)), y = Entre((p.Y - lado / 2f - tela.Top) / (tela.Height - lado));
        int esquerda = p.X - tela.Left, direita = tela.Right - p.X, cima = p.Y - tela.Top, baixo = tela.Bottom - p.Y;
        if (Math.Min(esquerda, direita) <= Math.Min(cima, baixo)) return new PointF(esquerda < direita ? 0 : 1, y);
        return new PointF(x, cima < baixo ? 0 : 1);
    }

    // Com a barra de tarefas aberta, fica fora dela.
    static Rectangle Area(Screen tela) { return Sistema.AreaDeTrabalhoAberta ? tela.WorkingArea : tela.Bounds; }

    public void Mostrar(bool sim)
    {
        if (!sim) { if (Visible) Hide(); return; }
        if (!Visible) Show();
        if (!arrastando) Pintar(); // a resolução pode ter mudado
        SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, 0x1 | 0x2 | 0x10); // a cada volta, porque o jogo pode ter passado para a frente
    }

    public void Arrastar(Point mouse)
    {
        var tela = Screen.FromPoint(mouse);
        monitor = tela.DeviceName;
        lugar = NaBorda(mouse, Area(tela), lado);
        Pintar();
    }

    protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); apertou = Cursor.Position; }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (e.Button != MouseButtons.Left) return;
        var agora = Cursor.Position;
        // Um tremor da mão não pode virar arraste, nem o arraste virar clique.
        if (Math.Abs(agora.X - apertou.X) + Math.Abs(agora.Y - apertou.Y) > DeviceDpi / 12) arrastando = true;
        if (arrastando) Arrastar(agora);
    }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left) return;
        if (arrastando) { arrastando = false; Salvar(); }
        else if (ClientRectangle.Contains(e.Location) && AoClicar != null) AoClicar();
    }
    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); saida.Start(); if (emCima) return; emCima = true; Pintar(); }
    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Pintar(); }

    // Escuro e discreto; vermelho com o mouse em cima.
    public static Bitmap Desenho(int lado, bool emCima)
    {
        var b = new Bitmap(lado, lado);
        using (var g = Graphics.FromImage(b))
        using (var fundo = new SolidBrush(emCima ? Visual.Vermelho : Visual.Escuro))
        using (var borda = new Pen(Color.FromArgb(150, Color.White), lado / 30f))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.FillEllipse(fundo, 1, 1, lado - 3, lado - 3);
            g.DrawEllipse(borda, 1, 1, lado - 3, lado - 3);
            Visual.Desligar(g, lado * 0.29f, lado * 0.27f, lado * 0.42f, Color.White);
        }
        return b;
    }
    public const byte Discreto = 120, Destacado = 245;

    void Pintar()
    {
        var tela = Area(Screen.AllScreens.FirstOrDefault(t => t.DeviceName == monitor) ?? Screen.PrimaryScreen);
        inteiro = new Rectangle(tela.Left + (int)((tela.Width - lado) * lugar.X), tela.Top + (int)((tela.Height - lado) * lugar.Y), lado, lado);
        var circulo = inteiro;
        int fora = lado * 7 / 10;
        bool deLado = lugar.X == 0 || lugar.X == 1;
        if (!emCima && !arrastando) circulo.Offset(deLado ? (int)(lugar.X * 2 - 1) * fora : 0, deLado ? 0 : (int)(lugar.Y * 2 - 1) * fora);
        Bounds = Rectangle.Intersect(circulo, tela); // só o pedaço que cabe: o resto apareceria no monitor ao lado ou na barra de tarefas
        IntPtr area = CreateCompatibleDC(IntPtr.Zero), imagem = IntPtr.Zero, antes = IntPtr.Zero;
        try
        {
            using (var b = Desenho(lado, emCima)) imagem = b.GetHbitmap(Color.FromArgb(0));
            antes = SelectObject(area, imagem);
            Point destino = Location, inicio = new Point(Left - circulo.Left, Top - circulo.Top);
            var tamanho = Size;
            var m = new Mistura { Opacidade = emCima ? Destacado : Discreto, Formato = 1 }; // 1 = a imagem tem transparência
            UpdateLayeredWindow(Handle, IntPtr.Zero, ref destino, ref tamanho, area, ref inicio, 0, ref m, 2);
        }
        finally
        {
            if (antes != IntPtr.Zero) SelectObject(area, antes);
            if (imagem != IntPtr.Zero) DeleteObject(imagem);
            DeleteDC(area);
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace Clipador
{
    class Config
    {
        public string FilePath;

        public string Monitor = "primary";
        public string Window = "";
        public bool WindowWgc = false; // window_capture=wgc: Windows.Graphics.Capture (records covered windows, max 60 fps)
        public int Fps = 0;
        public int Qp = 15;
        public bool Chroma444 = true;
        public bool H264 = false;
        public bool TenBit = false;
        public int ClipSeconds = 60;
        public int SegmentSeconds = 2;
        public string Hotkey = "F8";
        public string RecordHotkey = "F9";
        public bool Audio = true;
        public bool DrawMouse = false;
        public bool Sound = true;
        public string BufferDir = "";
        public string ClipsDir = "";
        public string FfmpegPath = "";
        public string Accent = Theme.DefaultAccent;
        public int Glow = 45;
        public bool Glass = true;
        public bool Animations = true;
        public bool Toast = false;

        const string DefaultText =
"; ============================================================\r\n" +
"; Genisis - configuracoes\r\n" +
"; Depois de editar, use \"Recarregar configuracoes\" no icone da bandeja.\r\n" +
"; ============================================================\r\n" +
"\r\n" +
"; Monitor gravado: primary (principal), um numero (1, 2...) ou o nome (\\\\.\\DISPLAY1)\r\n" +
"monitor=primary\r\n" +
"\r\n" +
"; Gravar so a janela de um app em vez da tela inteira: nome do executavel (ex.: cs2.exe).\r\n" +
"; Vazio = tela inteira. Se o app estiver fechado, o Genisis espera ele abrir.\r\n" +
"window=\r\n" +
"\r\n" +
"; Como gravar a janela: tela = recorta a tela na posicao da janela (ate 144+ fps; o que\r\n" +
"; estiver na frente dela tambem aparece). wgc = captura de janela do Windows (grava mesmo\r\n" +
"; coberta, mas o Windows limita a 60 fps).\r\n" +
"window_capture=tela\r\n" +
"\r\n" +
"; Quadros por segundo. 0 = igual a taxa de atualizacao do monitor (ex.: 144)\r\n" +
"fps=0\r\n" +
"\r\n" +
"; Qualidade (QP). Menor = mais fiel e arquivos maiores.\r\n" +
";   10 = praticamente identico a tela   15 = padrao (visualmente identico)\r\n" +
";   20 = muito bom, arquivos ~2x menores\r\n" +
"qp=15\r\n" +
"\r\n" +
"; 444 = cor completa (texto/HUD colorido nitido, igual a tela)\r\n" +
"; 420 = abre em mais players (app Fotos/Filmes do Windows, celular), cor levemente menos nitida\r\n" +
"chroma=444\r\n" +
"\r\n" +
"; Codec: hevc (melhor qualidade por MB) ou h264 (abre em qualquer lugar: Discord, WhatsApp,\r\n" +
"; navegador). h264 sempre usa 4:2:0 e gera arquivos maiores.\r\n" +
"codec=hevc\r\n" +
"\r\n" +
"; Profundidade de cor da conversao: 8 ou 10. 10 = cores saturadas ainda mais fieis\r\n" +
"; (vermelho/azul), mas abre em menos players. So vale para HEVC.\r\n" +
"bits=8\r\n" +
"\r\n" +
"; Duracao do clipe salvo, em segundos (tambem e o tamanho do buffer)\r\n" +
"clip_seconds=60\r\n" +
"\r\n" +
"; Tecla para salvar o clipe. Ex.: F8, Alt+F8, Ctrl+Shift+S\r\n" +
"; A tecla NAO e bloqueada: o jogo continua recebendo ela.\r\n" +
"hotkey=F8\r\n" +
"\r\n" +
"; Tecla para iniciar/parar uma gravacao completa (tela ou janela inteira, do inicio ao fim).\r\n" +
"; Usa a mesma captura do buffer: nao pesa mais no jogo. O video vai para a pasta dos clipes.\r\n" +
"record_hotkey=F9\r\n" +
"\r\n" +
"; Gravar o som do PC (1 = sim, 0 = nao)\r\n" +
"audio=1\r\n" +
"\r\n" +
"; Desenhar o cursor do Windows no video (1/0). Desligado por padrao: o ffmpeg desenha\r\n" +
"; alguns cursores com um quadrado branco atras. Mira e cursores do proprio jogo sempre aparecem.\r\n" +
"draw_mouse=0\r\n" +
"\r\n" +
"; Som de confirmacao ao salvar (1/0)\r\n" +
"sound=1\r\n" +
"\r\n" +
"; Pasta dos clipes (vazio = Videos\\Genisis; se ja existir Videos\\Clipador, usa ela)\r\n" +
"clips_dir=\r\n" +
"\r\n" +
"; Pasta do buffer temporario em disco (vazio = pasta 'buffer' ao lado do programa)\r\n" +
"; Use um SSD. Ocupa ~100-1500 MB dependendo da qualidade e do clip_seconds.\r\n" +
"buffer_dir=\r\n" +
"\r\n" +
"; Caminho do ffmpeg.exe (vazio = detectar automaticamente)\r\n" +
"ffmpeg=\r\n" +
"\r\n" +
"; Aparencia da interface: cor de destaque (#RRGGBB), intensidade dos reflexos (0-100),\r\n" +
"; vidro translucido (1/0), animacoes (1/0) e aviso flutuante ao salvar clipe (1/0)\r\n" +
"accent=#DDE4EC\r\n" +
"glow=45\r\n" +
"glass=1\r\n" +
"animations=1\r\n" +
"toast=0\r\n" +
"\r\n" +
"; Tamanho de cada pedaco do buffer em segundos (avancado)\r\n" +
"segment_seconds=2\r\n";

        public static Config Load(string path)
        {
            if (!File.Exists(path))
                File.WriteAllText(path, DefaultText, Encoding.UTF8);

            Config c = new Config();
            c.FilePath = path;
            foreach (string raw in File.ReadAllLines(path))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith(";") || line.StartsWith("#")) continue;
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string k = line.Substring(0, eq).Trim().ToLowerInvariant();
                string v = line.Substring(eq + 1).Trim();
                switch (k)
                {
                    case "monitor": c.Monitor = v.Length == 0 ? "primary" : v; break;
                    case "window": c.Window = v; break;
                    case "window_capture": c.WindowWgc = v.ToLowerInvariant() == "wgc"; break;
                    case "fps": c.Fps = Int(v, 0, 0, 500); break;
                    case "qp": c.Qp = Int(v, 15, 0, 51); break;
                    case "chroma": c.Chroma444 = v != "420"; break;
                    case "bits": c.TenBit = v == "10"; break;
                    case "codec": c.H264 = v.ToLowerInvariant() == "h264" || v.ToLowerInvariant() == "avc"; break;
                    case "clip_seconds": c.ClipSeconds = Int(v, 60, 5, 1800); break;
                    case "segment_seconds": c.SegmentSeconds = Int(v, 2, 1, 10); break;
                    case "hotkey": if (v.Length > 0) c.Hotkey = v; break;
                    case "record_hotkey": if (v.Length > 0) c.RecordHotkey = v; break;
                    case "audio": c.Audio = Bool(v, true); break;
                    case "draw_mouse": c.DrawMouse = Bool(v, false); break;
                    case "sound": c.Sound = Bool(v, true); break;
                    case "buffer_dir": c.BufferDir = v; break;
                    case "clips_dir": c.ClipsDir = v; break;
                    case "ffmpeg": c.FfmpegPath = v.Trim('"'); break;
                    // #7C5CFF was the old default (neon violet); move it to the new neutral default
                    case "accent": if (v.StartsWith("#") && v.Length == 7) c.Accent = v.ToUpperInvariant() == "#7C5CFF" ? Theme.DefaultAccent : v; break;
                    case "glow": c.Glow = Int(v, 45, 0, 100); break;
                    case "glass": c.Glass = Bool(v, true); break;
                    case "animations": c.Animations = Bool(v, true); break;
                    case "toast": c.Toast = Bool(v, true); break;
                }
            }
            return c;
        }

        public string ResolvedClipsDir()
        {
            if (ClipsDir.Length > 0) return Environment.ExpandEnvironmentVariables(ClipsDir);
            string videos = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
            string old = Path.Combine(videos, "Clipador");
            return Directory.Exists(old) ? old : Path.Combine(videos, Brand.Name);
        }

        public string ResolvedBufferDir()
        {
            if (BufferDir.Length > 0) return Environment.ExpandEnvironmentVariables(BufferDir);
            return Path.Combine(Program.AppDir, "buffer");
        }

        // Rewrites one key in the file, keeping comments and other lines.
        public void SetValue(string key, string value)
        {
            List<string> lines = new List<string>(File.ReadAllLines(FilePath));
            bool done = false;
            for (int i = 0; i < lines.Count; i++)
            {
                string t = lines[i].Trim();
                if (t.StartsWith(";") || t.StartsWith("#")) continue;
                int eq = t.IndexOf('=');
                if (eq > 0 && t.Substring(0, eq).Trim().ToLowerInvariant() == key)
                {
                    lines[i] = key + "=" + value;
                    done = true;
                    break;
                }
            }
            if (!done) lines.Add(key + "=" + value);
            File.WriteAllLines(FilePath, lines.ToArray(), Encoding.UTF8);
        }

        static int Int(string v, int def, int min, int max)
        {
            int r;
            if (!int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out r)) return def;
            return Math.Max(min, Math.Min(max, r));
        }

        static bool Bool(string v, bool def)
        {
            v = v.ToLowerInvariant();
            if (v == "1" || v == "true" || v == "sim" || v == "yes" || v == "on") return true;
            if (v == "0" || v == "false" || v == "nao" || v == "no" || v == "off") return false;
            return def;
        }
    }
}

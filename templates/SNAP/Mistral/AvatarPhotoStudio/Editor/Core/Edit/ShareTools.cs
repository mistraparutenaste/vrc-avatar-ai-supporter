using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>
    /// 画像をクリップボードへ入れる。Unity には画像のクリップボードの API が無いので、OS の仕組みを呼ぶ。
    ///   Windows … PowerShell(STA)で PNG 形式(透過が残る)・ビットマップ・ファイルの 3 つを入れる
    ///   macOS   … osascript で PNG として入れる
    ///   Linux   … xclip か wl-copy
    /// </summary>
    public static class ImageClipboard
    {
        /// <summary>PNG のファイルをクリップボードへ。失敗したら false と理由</summary>
        public static bool CopyPng(string path, out string error)
        {
            error = null;
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) { error = "ファイルが見つかりません。"; return false; }
            path = Path.GetFullPath(path);
            try
            {
                switch (Application.platform)
                {
                    case RuntimePlatform.WindowsEditor: return RunWindows(path, out error);
                    case RuntimePlatform.OSXEditor:
                        return Run("osascript", "-e \"set the clipboard to (read (POSIX file \\\"" + path.Replace("\"", "\\\"") + "\\\") as «class PNGf»)\"", null, out error);
                    default:
                        if (Run("xclip", "-selection clipboard -t image/png -i \"" + path + "\"", null, out error)) return true;
                        if (Run("sh", "-c \"wl-copy --type image/png < '" + path.Replace("'", "'\\''") + "'\"", null, out _)) return true;
                        error = "クリップボードへ入れるには xclip か wl-copy が必要です。";
                        return false;
                }
            }
            catch (Exception e)
            {
                error = e.Message;
                return false;
            }
        }

        static bool RunWindows(string path, out string error)
        {
            string p = path.Replace("'", "''");
            string script =
                "$ErrorActionPreference='Stop'\n" +
                "Add-Type -AssemblyName System.Windows.Forms\n" +
                "Add-Type -AssemblyName System.Drawing\n" +
                "$path='" + p + "'\n" +
                "$bytes=[IO.File]::ReadAllBytes($path)\n" +
                "$img=[Drawing.Image]::FromStream((New-Object IO.MemoryStream(,$bytes)))\n" +
                "$data=New-Object Windows.Forms.DataObject\n" +
                "$data.SetData('PNG',$false,(New-Object IO.MemoryStream(,$bytes)))\n" +
                "$data.SetImage($img)\n" +
                "$files=New-Object Collections.Specialized.StringCollection\n" +
                "[void]$files.Add($path)\n" +
                "$data.SetFileDropList($files)\n" +
                "[Windows.Forms.Clipboard]::SetDataObject($data,$true,5,200)\n";
            string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
            return Run("powershell.exe", "-NoProfile -NonInteractive -STA -ExecutionPolicy Bypass -EncodedCommand " + encoded, null, out error);
        }

        static bool Run(string exe, string args, string stdin, out string error)
        {
            error = null;
            var psi = new ProcessStartInfo(exe, args)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardError = true, RedirectStandardOutput = true, RedirectStandardInput = stdin != null,
            };
            try
            {
                using (var proc = Process.Start(psi))
                {
                    if (proc == null) { error = exe + " を起動できませんでした。"; return false; }
                    if (stdin != null) { proc.StandardInput.Write(stdin); proc.StandardInput.Close(); }
                    var errTask = proc.StandardError.ReadToEndAsync();
                    proc.StandardOutput.ReadToEndAsync();
                    if (!proc.WaitForExit(15000))
                    {
                        try { proc.Kill(); } catch { /* もう終わっている */ }
                        error = "クリップボードへのコピーが時間内に終わりませんでした。";
                        return false;
                    }
                    if (proc.ExitCode != 0)
                    {
                        string msg = errTask.Wait(1000) ? errTask.Result : "";
                        error = string.IsNullOrWhiteSpace(msg) ? $"{exe} が失敗しました(終了コード {proc.ExitCode})。" : FirstLine(msg);
                        return false;
                    }
                    return true;
                }
            }
            catch (Exception e)
            {
                error = exe + " を使えませんでした: " + e.Message;
                return false;
            }
        }

        static string FirstLine(string s)
        {
            s = s.Trim();
            int i = s.IndexOf('\n');
            return i > 0 ? s.Substring(0, i).Trim() : s;
        }

        /// <summary>クリップボード用の一時ファイルの置き場所(Library の中。消しても困らない)</summary>
        public static string TempFolder => Path.Combine(Directory.GetParent(Application.dataPath).FullName, "Library", "AvatarPhotoStudio", "Clipboard");

        /// <summary>一時ファイルを古いものから消す(10 個より多いとき)</summary>
        public static void CleanTemp()
        {
            try
            {
                if (!Directory.Exists(TempFolder)) return;
                var files = new DirectoryInfo(TempFolder).GetFiles("*.png");
                Array.Sort(files, (a, b) => b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc));
                for (int i = 10; i < files.Length; i++) files[i].Delete();
            }
            catch (Exception e) { Debug.LogWarning("[SNAP] 一時ファイルを消せませんでした: " + e.Message); }
        }
    }

    /// <summary>
    /// X(旧 Twitter)への投稿の手伝い。投稿は本人が X の画面で行う(このツールは自動で投稿しない)。
    ///   - 投稿画面を開く:https://x.com/intent/post?text=…(画像は付けられないので、先にクリップボードへ入れて Ctrl+V で貼ってもらう)
    ///   - 切り抜きの目安:タイムラインで何枚目として出るかで、表示される縦横比が変わる
    /// </summary>
    public static class XShare
    {
        public const string IntentUrl = "https://x.com/intent/post?text=";

        /// <summary>OS に合わせた貼り付けショートカット表記</summary>
        public static string PasteShortcut => Application.platform == RuntimePlatform.OSXEditor ? "Cmd+V" : "Ctrl+V";

        /// <summary>
        /// X の投稿画面を開く。X の Web 投稿 URL はローカル画像を自動添付できないため、
        /// ブラウザが前面に出て通知が隠れる前に Ctrl+V(Cmd+V)貼り付け案内を表示する(「次回から表示しない」選択可)。
        /// コピー失敗時は保存先フォルダを開く案内へフォールバックする。
        /// </summary>
        public static bool OpenPostWithPasteGuide(
            string text, bool copied, string imagePath, string copyError, EditSettings settings,
            Action<string, double> showNotification, Action<string, MessageType> showMessage)
        {
            string key = PasteShortcut;
            if (copied)
            {
                if (settings == null || !settings.HideXPasteGuide)
                {
                    int choice = EditorUtility.DisplayDialogComplex(
                        "X の投稿画面を開きます",
                        $"画像をクリップボードにコピーしました。\n\nX の仕様上、画像は自動添付されないため、\n開いた投稿画面で {key} で貼り付けてください。",
                        "X を開く", "キャンセル", "X を開く(次回から表示しない)");
                    if (choice == 1)
                    {
                        showNotification?.Invoke($"画像をコピー済みです({key} で貼れます)", 2.5);
                        return false;
                    }
                    if (choice == 2 && settings != null)
                    {
                        settings.HideXPasteGuide = true;
                        settings.Save();
                    }
                }
                Application.OpenURL(IntentFor(text));
                showNotification?.Invoke($"画像をコピーしました。\nX の画面で {key} で貼って投稿してください", 4.0);
                return true;
            }

            string errDetail = string.IsNullOrEmpty(copyError) ? "原因不明のエラー" : copyError;
            showMessage?.Invoke("クリップボードに入れられませんでした: " + errDetail, MessageType.Warning);
            bool openAnyway = EditorUtility.DisplayDialog(
                "画像をコピーできませんでした",
                $"クリップボードへのコピーに失敗しました:\n{errDetail}\n\n画像の保存先を開きますので、X の投稿画面へドラッグ＆ドロップしてください。",
                "X とフォルダを開く", "キャンセル");
            if (!openAnyway) return false;
            if (!string.IsNullOrEmpty(imagePath) && File.Exists(imagePath))
                EditorUtility.RevealInFinder(imagePath);
            Application.OpenURL(IntentFor(text));
            showNotification?.Invoke("X の投稿画面と画像フォルダを開きました", 4.0);
            return true;
        }

        /// <summary>投稿文のテンプレの置き換え</summary>
        public static string FillTemplate(string template, string avatar, string pose, string hashtags, DateTime date)
        {
            string s = template ?? "";
            s = s.Replace("{アバター}", avatar ?? "").Replace("{ポーズ}", pose ?? "").Replace("{日付}", date.ToString("yyyy/MM/dd"))
                 .Replace("{ハッシュタグ}", hashtags ?? "");
            return s.Trim();
        }

        public static string IntentFor(string text) => IntentUrl + Uri.EscapeDataString(text ?? "");

        /// <summary>
        /// タイムラインで表示される縦横比(幅 / 高さ)の目安。count 枚で投稿したときの index 枚目(0 から)。
        /// 1 枚:縦長は 3:4、横長は 2:1 まで、その中ならそのまま / 2 枚:8:9 / 3 枚:1 枚目 8:9、ほか 16:9 / 4 枚:16:9
        /// </summary>
        public static float DisplayAspect(int count, int index, float imageAspect)
        {
            switch (Mathf.Clamp(count, 1, 4))
            {
                case 1: return Mathf.Clamp(imageAspect, 3f / 4f, 2f);
                case 2: return 8f / 9f;
                case 3: return index == 0 ? 8f / 9f : 16f / 9f;
                default: return 16f / 9f;
            }
        }

        /// <summary>画像の中で、表示される範囲(中央を使う。割合・左下原点)</summary>
        public static Rect VisibleRect(float imageAspect, float displayAspect)
        {
            if (imageAspect > displayAspect)
            {
                float w = displayAspect / imageAspect;
                return new Rect((1f - w) * 0.5f, 0f, w, 1f);
            }
            float h = imageAspect / displayAspect;
            return new Rect(0f, (1f - h) * 0.5f, 1f, h);
        }

        /// <summary>タイムラインの並びの中での、各画像の枠(全体を 1 とした割合・左上原点)。全体の縦横比も返す</summary>
        public static Rect[] Layout(int count, float firstAspect, out float containerAspect)
        {
            const float g = 0.008f; // 画像の間のすき間
            switch (Mathf.Clamp(count, 1, 4))
            {
                case 1:
                    containerAspect = DisplayAspect(1, 0, firstAspect);
                    return new[] { new Rect(0, 0, 1, 1) };
                case 2:
                    containerAspect = 16f / 9f;
                    return new[] { new Rect(0, 0, 0.5f - g, 1), new Rect(0.5f + g, 0, 0.5f - g, 1) };
                case 3:
                    containerAspect = 16f / 9f;
                    return new[] { new Rect(0, 0, 0.5f - g, 1), new Rect(0.5f + g, 0, 0.5f - g, 0.5f - g * 1.78f), new Rect(0.5f + g, 0.5f + g * 1.78f, 0.5f - g, 0.5f - g * 1.78f) };
                default:
                    containerAspect = 16f / 9f;
                    float h = 0.5f - g * 1.78f;
                    return new[] { new Rect(0, 0, 0.5f - g, h), new Rect(0.5f + g, 0, 0.5f - g, h), new Rect(0, 1 - h, 0.5f - g, h), new Rect(0.5f + g, 1 - h, 0.5f - g, h) };
            }
        }
    }

    /// <summary>
    /// PNG に短い印(tEXt チャンク)を入れる・読む。撮影時に透かしを入れた写真に印を付け、仕上げで二重に入れないために使う
    /// </summary>
    public static class PngMeta
    {
        public const string Key = "SNAP-AvatarPhotoStudio";

        /// <summary>IHDR の後ろに tEXt(キーワード + 値)を足した PNG を返す。PNG でなければそのまま</summary>
        public static byte[] AddText(byte[] png, string keyword, string value)
        {
            if (png == null || png.Length < 33 || !IsPng(png)) return png;
            int ihdrEnd = 8 + 8 + ReadInt(png, 8) + 4; // 署名 + (長さ・種類) + データ + CRC
            var data = Encoding.ASCII.GetBytes(keyword + "\0" + value);
            var chunk = new byte[12 + data.Length];
            WriteInt(chunk, 0, data.Length);
            Encoding.ASCII.GetBytes("tEXt", 0, 4, chunk, 4);
            Buffer.BlockCopy(data, 0, chunk, 8, data.Length);
            WriteInt(chunk, 8 + data.Length, (int)Crc(chunk, 4, 4 + data.Length));
            var result = new byte[png.Length + chunk.Length];
            Buffer.BlockCopy(png, 0, result, 0, ihdrEnd);
            Buffer.BlockCopy(chunk, 0, result, ihdrEnd, chunk.Length);
            Buffer.BlockCopy(png, ihdrEnd, result, ihdrEnd + chunk.Length, png.Length - ihdrEnd);
            return result;
        }

        /// <summary>tEXt の値を読む(無ければ null)。画像のデータ(IDAT)より前だけを見る</summary>
        public static string GetText(byte[] png, string keyword)
        {
            if (png == null || !IsPng(png)) return null;
            int pos = 8;
            while (pos + 8 <= png.Length)
            {
                int len = ReadInt(png, pos);
                if (len < 0 || pos + 12 + len > png.Length) break;
                string type = Encoding.ASCII.GetString(png, pos + 4, 4);
                if (type == "IDAT" || type == "IEND") break;
                if (type == "tEXt")
                {
                    string s = Encoding.ASCII.GetString(png, pos + 8, len);
                    int z = s.IndexOf('\0');
                    if (z > 0 && s.Substring(0, z) == keyword) return s.Substring(z + 1);
                }
                pos += 12 + len;
            }
            return null;
        }

        /// <summary>ファイルの頭だけ読んで印を探す</summary>
        public static string GetTextFromFile(string path, string keyword)
        {
            try
            {
                using (var fs = File.OpenRead(path))
                {
                    var buf = new byte[Math.Min(fs.Length, 64 * 1024)];
                    int n = fs.Read(buf, 0, buf.Length);
                    if (n < buf.Length) Array.Resize(ref buf, n);
                    return GetText(buf, keyword);
                }
            }
            catch { return null; }
        }

        static bool IsPng(byte[] b) => b.Length > 8 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47;

        static int ReadInt(byte[] b, int i) => (b[i] << 24) | (b[i + 1] << 16) | (b[i + 2] << 8) | b[i + 3];

        static void WriteInt(byte[] b, int i, int v)
        {
            b[i] = (byte)(v >> 24); b[i + 1] = (byte)(v >> 16); b[i + 2] = (byte)(v >> 8); b[i + 3] = (byte)v;
        }

        static uint[] _table;

        static uint Crc(byte[] b, int start, int len)
        {
            if (_table == null)
            {
                _table = new uint[256];
                for (uint n = 0; n < 256; n++)
                {
                    uint c = n;
                    for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
                    _table[n] = c;
                }
            }
            uint crc = 0xFFFFFFFFu;
            for (int i = start; i < start + len; i++) crc = _table[(crc ^ b[i]) & 0xFF] ^ (crc >> 8);
            return crc ^ 0xFFFFFFFFu;
        }
    }
}

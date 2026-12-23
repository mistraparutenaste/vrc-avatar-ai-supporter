using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.Media;
using UnityEngine;
using Object = UnityEngine.Object;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>
    /// 動画の書き出し先(形式ごと)。Add でコマを 1 枚ずつ渡し、Finish で仕上げる。
    /// Finish せずに Dispose したら(キャンセル・失敗)、作りかけのファイルを消す
    /// </summary>
    public abstract class VideoSink : IDisposable
    {
        public string OutputPath { get; protected set; }
        public int Frames { get; protected set; }
        /// <summary>書き出したファイル(連番 PNG はフォルダの中の合計)の大きさ</summary>
        public long Bytes { get; protected set; }
        protected bool Finished;

        public abstract void Add(Texture2D frame);

        /// <summary>仕上げる。progress(0〜1)が true を返したら中止。書けたら true</summary>
        public abstract bool Finish(Func<float, bool> progress);

        public abstract void Dispose();

        /// <summary>
        /// format の書き出し先を作る。path は拡張子なし(連番 PNG はフォルダの名前)。
        /// transparent は背景が透過か(GIF は透過 GIF、MP4 は matte の色の上に重ねる)
        /// </summary>
        public static VideoSink Create(int format, string pathWithoutExt, int width, int height, int fps, bool transparent, Color matte)
        {
            switch (format)
            {
                case VideoFormat.Mp4: return new Mp4Sink(UniquePath(pathWithoutExt, ".mp4"), width, height, fps, transparent ? matte : (Color?)null);
                case VideoFormat.Gif: return new GifSink(UniquePath(pathWithoutExt, ".gif"), width, height, fps, transparent);
                default: return new PngSink(UniquePath(pathWithoutExt, ""));
            }
        }

        static string UniquePath(string pathWithoutExt, string ext)
        {
            string path = pathWithoutExt + ext;
            for (int i = 2; File.Exists(path) || Directory.Exists(path); i++) path = $"{pathWithoutExt}_{i}{ext}";
            return path;
        }

        protected static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>MP4(H.264)。Unity エディタの MediaEncoder を使う(Windows・macOS)</summary>
    sealed class Mp4Sink : VideoSink
    {
        MediaEncoder _encoder;
        Texture2D _buffer;
        readonly int _w, _h;
        readonly Color? _matte;

        public Mp4Sink(string path, int width, int height, int fps, Color? matte)
        {
            OutputPath = path;
            _w = width; _h = height;
            _matte = matte;
            Directory.CreateDirectory(Path.GetDirectoryName(path) ?? ".");
            var attr = new VideoTrackAttributes
            {
                frameRate = new MediaRational(Mathf.Max(1, fps)),
                width = (uint)width,
                height = (uint)height,
                includeAlpha = false,
                bitRateMode = VideoBitrateMode.High,
            };
            _encoder = new MediaEncoder(path, attr);
            _buffer = new Texture2D(width, height, TextureFormat.RGBA32, false, false) { hideFlags = HideFlags.HideAndDontSave };
        }

        public override void Add(Texture2D frame)
        {
            if (_encoder == null) throw new InvalidOperationException("finished");
            var px = frame.GetPixels32();
            if (_matte.HasValue)
            {
                // MP4 は透過できないので、背景の色の上に重ねる
                var m = (Color32)_matte.Value;
                for (int i = 0; i < px.Length; i++)
                {
                    int a = px[i].a;
                    if (a == 255) continue;
                    px[i].r = (byte)((px[i].r * a + m.r * (255 - a)) / 255);
                    px[i].g = (byte)((px[i].g * a + m.g * (255 - a)) / 255);
                    px[i].b = (byte)((px[i].b * a + m.b * (255 - a)) / 255);
                    px[i].a = 255;
                }
            }
            _buffer.SetPixels32(px);
            _buffer.Apply(false);
            _encoder.AddFrame(_buffer);
            Frames++;
        }

        public override bool Finish(Func<float, bool> progress)
        {
            _encoder?.Dispose();
            _encoder = null;
            Finished = true;
            Bytes = File.Exists(OutputPath) ? new FileInfo(OutputPath).Length : 0;
            return Bytes > 0;
        }

        public override void Dispose()
        {
            _encoder?.Dispose();
            _encoder = null;
            if (_buffer != null) Object.DestroyImmediate(_buffer);
            _buffer = null;
            if (!Finished) TryDelete(OutputPath);
        }
    }

    /// <summary>GIF(→ GifWriter)</summary>
    sealed class GifSink : VideoSink
    {
        GifWriter _writer;
        byte[] _bytes;

        public GifSink(string path, int width, int height, int fps, bool transparent)
        {
            OutputPath = path;
            Directory.CreateDirectory(Path.GetDirectoryName(path) ?? ".");
            _writer = new GifWriter(path, width, height, fps, transparent);
        }

        public override void Add(Texture2D frame)
        {
            var px = frame.GetPixels32();
            int n = px.Length * 4;
            if (_bytes == null || _bytes.Length != n) _bytes = new byte[n];
            for (int i = 0, o = 0; i < px.Length; i++, o += 4)
            {
                _bytes[o] = px[i].r; _bytes[o + 1] = px[i].g; _bytes[o + 2] = px[i].b; _bytes[o + 3] = px[i].a;
            }
            _writer.Add(_bytes, true); // Unity のテクスチャは下の行から
            Frames++;
        }

        public override bool Finish(Func<float, bool> progress)
        {
            bool ok = _writer.Finish(progress);
            Finished = ok;
            Bytes = ok ? _writer.FileBytes : 0;
            _writer = null;
            return ok;
        }

        public override void Dispose()
        {
            _writer?.Dispose(); // Finish していなければ、作りかけを消す
            _writer = null;
        }
    }

    /// <summary>連番 PNG(フォルダに frame_0001.png …)</summary>
    sealed class PngSink : VideoSink
    {
        readonly List<string> _written = new List<string>();

        public PngSink(string folder)
        {
            OutputPath = folder;
            Directory.CreateDirectory(folder);
        }

        public override void Add(Texture2D frame)
        {
            string path = Path.Combine(OutputPath, $"frame_{Frames + 1:0000}.png");
            var bytes = frame.EncodeToPNG();
            File.WriteAllBytes(path, bytes);
            _written.Add(path);
            Bytes += bytes.LongLength;
            Frames++;
        }

        public override bool Finish(Func<float, bool> progress)
        {
            Finished = Frames > 0;
            return Finished;
        }

        public override void Dispose()
        {
            if (Finished) return;
            foreach (var p in _written) TryDelete(p);
            try { if (Directory.Exists(OutputPath) && Directory.GetFileSystemEntries(OutputPath).Length == 0) Directory.Delete(OutputPath); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}

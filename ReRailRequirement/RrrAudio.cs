using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Audio;

namespace ReRailRequirement
{
    /// <summary>
    /// Sounds aus dem Mod-Ordner "Sounds" (16-Bit-PCM-WAV):
    ///   DM1U:  dm1u_start / dm1u_loop / dm1u_end              – während das Fahrzeug gezogen wird
    ///   Kran:  crane_engine_start / _loop / _end              – die ganze Kranarbeit (Einschwenken bis Grundstellung)
    ///          crane_pneumatic_loop                           – die ganze Kranarbeit
    ///          crane_winch_start / _loop / _end               – nur während der Kran das Fahrzeug bewegt
    /// Fehlt eine Loop-Datei, wird ein Ersatzsound im Code erzeugt.
    /// </summary>
    internal static class RrrAudio
    {
        /// <summary>Vanilla-Aufgleis-Sound (aus dem RerailController übernommen) – spielt beim eigentlichen Aufgleisen.</summary>
        public static AudioClip RerailClip;
        /// <summary>100 % in den Einstellungen = 20 % der bisherigen Lautstärke.</summary>
        public const float VolumeScale = 0.2f;
        public static float Volume01 => Main.Local.soundVolume * VolumeScale;

        private static readonly Dictionary<string, AudioClip> Clips = new Dictionary<string, AudioClip>();
        private static AudioClip _silent;
        private static AudioMixerGroup _group;
        private static bool _groupSearched;

        public static AudioClip Silent
        {
            get
            {
                if (_silent == null) _silent = AudioClip.Create("RRR_silent", 256, 1, 44100, false);
                return _silent;
            }
        }

        /// <summary>Start → Schleife → Ende auf einem Objekt (z. B. DM1U, Kranturm).</summary>
        public static LoopSound Play(GameObject host, string baseName, float gain = 1f)
        {
            if (host == null) return null;
            AudioClip loop = Get(baseName + "_loop") ?? Generated(baseName);
            if (loop == null) return null;
            var s = host.AddComponent<LoopSound>();
            s.Begin(Get(baseName + "_start"), loop, Get(baseName + "_end"), gain);
            return s;
        }

        /// <summary>Einzelner Sound aus "Sounds/&lt;name&gt;.wav" (null, wenn die Datei fehlt).</summary>
        public static AudioClip Clip(string name) => Get(name);

        internal static AudioSource NewSource(GameObject host)
        {
            var src = host.AddComponent<AudioSource>();
            src.playOnAwake = false;
            src.spatialBlend = 1f;
            src.rolloffMode = AudioRolloffMode.Linear;
            src.minDistance = 5f;
            src.maxDistance = 120f;
            src.dopplerLevel = 0f;
            src.outputAudioMixerGroup = MixerGroup();
            return src;
        }

        private static AudioMixerGroup MixerGroup()
        {
            if (!_groupSearched)
            {
                _groupSearched = true;
                try
                {
                    var am = UnityEngine.Object.FindObjectOfType<AudioManager>();
                    if (am != null) _group = am.derailGroup != null ? am.derailGroup : am.collisionGroup;
                }
                catch { }
            }
            return _group;
        }

        private static AudioClip Get(string name)
        {
            if (Clips.TryGetValue(name, out var c)) return c;
            c = LoadWav(name + ".wav");
            Clips[name] = c;
            return c;
        }

        // ------------------------------------------------------------------ Ersatzsounds (nur wenn Dateien fehlen)

        private const int Rate = 44100;

        private static AudioClip Generated(string baseName)
        {
            string key = "gen_" + baseName;
            if (Clips.TryGetValue(key, out var c) && c != null) return c;
            c = baseName.StartsWith("dm1u") || baseName.Contains("winch") ? GenerateWinch() : GenerateEngine();
            Clips[key] = c;
            return c;
        }

        private static AudioClip GenerateEngine()
        {
            int n = Rate * 4;
            var data = new float[n];
            var rnd = new System.Random(187);
            float lp = 0f;
            for (int i = 0; i < n; i++)
            {
                float t = i / (float)Rate;
                float fire = 0.5f + 0.5f * Mathf.Sin(2f * Mathf.PI * 24f * t);
                float rumble = 0.55f * Mathf.Sin(2f * Mathf.PI * 36f * t) + 0.25f * Mathf.Sin(2f * Mathf.PI * 72f * t);
                lp += ((float)rnd.NextDouble() * 2f - 1f - lp) * 0.08f;
                data[i] = (rumble * (0.6f + 0.4f * fire) + lp * 0.35f) * 0.55f;
            }
            return MakeClip("RRR_gen_engine", Crossfade(data, Rate / 10));
        }

        private static AudioClip GenerateWinch()
        {
            int n = Rate * 2;
            var data = new float[n];
            var rnd = new System.Random(4711);
            int clickEvery = Rate / 8;
            for (int i = 0; i < n; i++)
            {
                float t = i / (float)Rate;
                float hum = 0.35f * Mathf.Sin(2f * Mathf.PI * 100f * t) + 0.18f * Mathf.Sin(2f * Mathf.PI * 200f * t);
                int k = i % clickEvery;
                float click = k < 600 ? ((float)rnd.NextDouble() * 2f - 1f) * Mathf.Exp(-k / 120f) * 0.6f : 0f;
                data[i] = (hum + click) * 0.5f;
            }
            return MakeClip("RRR_gen_winch", Crossfade(data, Rate / 20));
        }

        private static AudioClip MakeClip(string name, float[] data)
        {
            var clip = AudioClip.Create(name, data.Length, 1, Rate, false);
            clip.SetData(data, 0);
            return clip;
        }

        private static float[] Crossfade(float[] data, int len)
        {
            int n = data.Length - len;
            var res = new float[n];
            Array.Copy(data, res, n);
            for (int i = 0; i < len; i++)
            {
                float w = i / (float)len;
                res[i] = data[i] * w + data[n + i] * (1f - w);
            }
            return res;
        }

        // ------------------------------------------------------------------ WAV laden (16-Bit-PCM)

        private static AudioClip LoadWav(string fileName)
        {
            try
            {
                string path = Path.Combine(Main.Mod?.Path ?? "", "Sounds", fileName);
                if (!File.Exists(path)) return null;
                byte[] b = File.ReadAllBytes(path);
                if (b.Length < 44 || b[0] != 'R' || b[1] != 'I' || b[2] != 'F' || b[3] != 'F') return null;

                int channels = 1, rate = Rate, bits = 16, pos = 12, dataPos = -1, dataLen = 0;
                while (pos + 8 <= b.Length)
                {
                    string id = System.Text.Encoding.ASCII.GetString(b, pos, 4);
                    int size = BitConverter.ToInt32(b, pos + 4);
                    if (id == "fmt ")
                    {
                        channels = BitConverter.ToInt16(b, pos + 10);
                        rate = BitConverter.ToInt32(b, pos + 12);
                        bits = BitConverter.ToInt16(b, pos + 22);
                    }
                    else if (id == "data")
                    {
                        dataPos = pos + 8;
                        dataLen = Math.Min(size, b.Length - dataPos);
                        break;
                    }
                    pos += 8 + size + (size & 1);
                }
                if (dataPos < 0 || bits != 16 || channels < 1)
                {
                    ModLog.Warn($"{fileName}: nur 16-Bit-PCM-WAV wird unterstützt");
                    return null;
                }

                int samples = dataLen / 2;
                var data = new float[samples];
                for (int i = 0; i < samples; i++) data[i] = BitConverter.ToInt16(b, dataPos + i * 2) / 32768f;
                var clip = AudioClip.Create("RRR_" + fileName, samples / channels, channels, rate, false);
                clip.SetData(data, 0);
                ModLog.Info($"Sound geladen: {fileName}");
                return clip;
            }
            catch (Exception ex)
            {
                ModLog.Warn($"{fileName} konnte nicht geladen werden: {ex.Message}");
                return null;
            }
        }
    }

    /// <summary>
    /// Start-Clip → nahtlose Schleife (PlayScheduled auf dem DSP-Takt) → bei Stop() End-Clip, Schleife blendet kurz aus.
    /// </summary>
    internal sealed class LoopSound : MonoBehaviour
    {
        private AudioSource _start, _loop, _end;
        private float _gain = 1f, _fade = 1f, _pitch = 1f;
        private bool _stopping;
        private double _endTime;

        /// <summary>Tonhöhe (z. B. etwas höher, wenn der Kran schwenkt).</summary>
        public float Pitch { set => _pitch = value; }

        public void Begin(AudioClip start, AudioClip loop, AudioClip end, float gain)
        {
            _gain = gain;
            _start = RrrAudio.NewSource(gameObject);
            _loop = RrrAudio.NewSource(gameObject);
            _end = RrrAudio.NewSource(gameObject);
            _loop.clip = loop;
            _loop.loop = true;
            _end.clip = end;
            ApplyVolume();

            double t0 = AudioSettings.dspTime + 0.05;
            if (start != null)
            {
                _start.clip = start;
                _start.PlayScheduled(t0);
                _loop.PlayScheduled(t0 + start.samples / (double)start.frequency);
            }
            else _loop.PlayScheduled(t0);
        }

        /// <summary>Hörweite begrenzen (m).</summary>
        public void SetRange(float max)
        {
            foreach (var src in new[] { _start, _loop, _end })
            {
                if (src == null) continue;
                src.maxDistance = max;
                src.minDistance = Mathf.Min(src.minDistance, max / 3f);
            }
        }

        public void Stop()
        {
            if (_stopping) return;
            _stopping = true;
            if (_start.isPlaying) _start.Stop(); // Ende kommt mitten im Start → direkt auf das Ende
            if (_end.clip != null)
            {
                _end.Play();
                _endTime = AudioSettings.dspTime + _end.clip.samples / (double)_end.clip.frequency + 0.1;
            }
            else _endTime = AudioSettings.dspTime + 0.3;
        }

        private void ApplyVolume()
        {
            float v = RrrAudio.Volume01 * _gain;
            if (_start != null) { _start.volume = v; _start.pitch = _pitch; }
            if (_loop != null) { _loop.volume = v * _fade; _loop.pitch = _pitch; }
            if (_end != null) _end.volume = v;
        }

        private void Update()
        {
            if (_stopping)
            {
                _fade = Mathf.MoveTowards(_fade, 0f, Time.deltaTime / 0.15f); // Schleife in das Ende überblenden
                if (_fade <= 0f && _loop.isPlaying) _loop.Stop();
                if (AudioSettings.dspTime >= _endTime)
                {
                    Destroy(this);
                    return;
                }
            }
            ApplyVolume();
        }

        private void OnDestroy()
        {
            if (_start != null) Destroy(_start);
            if (_loop != null) Destroy(_loop);
            if (_end != null) Destroy(_end);
        }
    }
}

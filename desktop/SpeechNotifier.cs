using System;
using System.Globalization;
using System.IO;
using System.Media;
using System.Speech.Synthesis;
using System.Threading;

namespace AlertasMP
{
    public class SpeechNotifier : IDisposable
    {
        private readonly object _lock = new object();
        private readonly SpeechSynthesizer _synth;
        private readonly byte[] _chimeWav;

        public SpeechNotifier()
        {
            _synth = new SpeechSynthesizer();
            _synth.Volume = 100;
            _synth.Rate = 0;

            try
            {
                foreach (var voice in _synth.GetInstalledVoices())
                {
                    if (voice.Enabled && voice.VoiceInfo.Culture.TwoLetterISOLanguageName.Equals("es", StringComparison.OrdinalIgnoreCase))
                    {
                        _synth.SelectVoice(voice.VoiceInfo.Name);
                        break;
                    }
                }
            }
            catch
            {
                // Usar voz por defecto de Windows si no hay voz en español.
            }

            _chimeWav = BuildPleasantChimeWav();
        }

        public void AnnouncePayment(decimal amount, string template, bool playChime, bool speakVoice)
        {
            ThreadPool.QueueUserWorkItem(_ =>
            {
                lock (_lock)
                {
                    try
                    {
                        string text = null;
                        if (speakVoice)
                        {
                            string spokenAmount = FormatAmountForSpeech(amount);
                            text = string.IsNullOrWhiteSpace(template)
                                ? "Transferencia de " + spokenAmount
                                : template.Replace("{monto}", spokenAmount);
                        }

                        if (playChime && _chimeWav != null && speakVoice && !string.IsNullOrEmpty(text))
                        {
                            // Reproducir la campanita mientras sintetizamos la voz en RAM en paralelo
                            // para eliminar la demora de arranque de SAPI al terminar el sonido.
                            var sw = System.Diagnostics.Stopwatch.StartNew();
                            using (var chimeMs = new MemoryStream(_chimeWav))
                            using (var chimePlayer = new SoundPlayer(chimeMs))
                            {
                                chimePlayer.Play();

                                byte[] speechWav = SynthesizeToWavBytes(text);
                                int remainingMs = 280 - (int)sw.ElapsedMilliseconds;
                                if (remainingMs > 0)
                                {
                                    Thread.Sleep(remainingMs);
                                }

                                if (speechWav != null && speechWav.Length > 44)
                                {
                                    using (var speechMs = new MemoryStream(speechWav))
                                    using (var speechPlayer = new SoundPlayer(speechMs))
                                    {
                                        speechPlayer.PlaySync();
                                    }
                                    return;
                                }
                            }

                            _synth.SetOutputToDefaultAudioDevice();
                            _synth.Speak(text);
                            return;
                        }

                        if (playChime && _chimeWav != null)
                        {
                            using (var ms = new MemoryStream(_chimeWav))
                            using (var player = new SoundPlayer(ms))
                            {
                                player.PlaySync();
                            }
                        }

                        if (speakVoice && !string.IsNullOrEmpty(text))
                        {
                            _synth.SetOutputToDefaultAudioDevice();
                            _synth.Speak(text);
                        }
                    }
                    catch
                    {
                        // Evitar que un error de audio detenga el monitoreo.
                    }
                }
            });
        }

        private byte[] SynthesizeToWavBytes(string text)
        {
            try
            {
                using (var ms = new MemoryStream())
                {
                    _synth.SetOutputToWaveStream(ms);
                    _synth.Speak(text);
                    _synth.SetOutputToNull();
                    return ms.ToArray();
                }
            }
            catch
            {
                return null;
            }
        }

        public static string FormatAmountForSpeech(decimal amount)
        {
            decimal rounded = Math.Round(amount, 2);
            long whole = (long)Math.Truncate(rounded);
            int cents = (int)Math.Round((rounded - whole) * 100);

            string wholeWords = NumberToSpanish(whole, true);
            string pesoUnit = whole == 1 ? " peso" : (whole >= 1000000 && whole % 1000000 == 0 ? " de pesos" : " pesos");

            if (cents == 0)
            {
                return wholeWords + pesoUnit;
            }

            string centsWords = NumberToSpanish(cents, true);
            string centUnit = cents == 1 ? " centavo" : " centavos";
            return wholeWords + pesoUnit + " con " + centsWords + centUnit;
        }

        public static string NumberToSpanish(long n, bool apocopate = false)
        {
            if (n < 0) return "menos " + NumberToSpanish(-n, apocopate);
            if (n == 0) return "cero";

            if (n < 30)
            {
                string[] under30 = {
                    "", "uno", "dos", "tres", "cuatro", "cinco", "seis", "siete", "ocho", "nueve",
                    "diez", "once", "doce", "trece", "catorce", "quince", "dieciséis", "diecisiete", "dieciocho", "diecinueve",
                    "veinte", "veintiuno", "veintidós", "veintitrés", "veinticuatro", "veinticinco", "veintiséis", "veintisiete", "veintiocho", "veintinueve"
                };
                if (apocopate && n == 1) return "un";
                if (apocopate && n == 21) return "veintiún";
                return under30[n];
            }

            if (n < 100)
            {
                string[] tens = { "", "", "", "treinta", "cuarenta", "cincuenta", "sesenta", "setenta", "ochenta", "noventa" };
                long t = n / 10;
                long r = n % 10;
                if (r == 0) return tens[t];
                return tens[t] + " y " + NumberToSpanish(r, apocopate);
            }

            if (n < 1000)
            {
                if (n == 100) return "cien";
                string[] hundreds = { "", "ciento", "doscientos", "trescientos", "cuatrocientos", "quinientos", "seiscientos", "setecientos", "ochocientos", "novecientos" };
                long h = n / 100;
                long r = n % 100;
                if (r == 0) return hundreds[h];
                return hundreds[h] + " " + NumberToSpanish(r, apocopate);
            }

            if (n < 1000000)
            {
                long thousands = n / 1000;
                long r = n % 1000;
                string prefix = thousands == 1 ? "mil" : NumberToSpanish(thousands, true) + " mil";
                if (r == 0) return prefix;
                return prefix + " " + NumberToSpanish(r, apocopate);
            }

            if (n < 1000000000000)
            {
                long millions = n / 1000000;
                long r = n % 1000000;
                string prefix = millions == 1 ? "un millón" : NumberToSpanish(millions, true) + " millones";
                if (r == 0) return prefix;
                return prefix + " " + NumberToSpanish(r, apocopate);
            }

            return n.ToString(CultureInfo.InvariantCulture);
        }

        public static string FormatAmountDisplay(decimal amount)
        {
            var arCulture = new CultureInfo("es-AR");
            return "$ " + amount.ToString("N2", arCulture);
        }

        // Genera un tono suave de dos notas (estilo caja registradora / notificacion) en memoria.
        private static byte[] BuildPleasantChimeWav()
        {
            const int sampleRate = 22050;
            const double duration1 = 0.10;
            const double duration2 = 0.18;
            int samples1 = (int)(sampleRate * duration1);
            int samples2 = (int)(sampleRate * duration2);
            int totalSamples = samples1 + samples2;
            short[] buffer = new short[totalSamples];

            double freq1 = 880.0;   // A5
            double freq2 = 1318.51; // E6

            for (int i = 0; i < samples1; i++)
            {
                double t = (double)i / sampleRate;
                double env = Math.Sin(Math.PI * i / samples1);
                double val = Math.Sin(2.0 * Math.PI * freq1 * t) * env * 0.35;
                buffer[i] = (short)(val * short.MaxValue);
            }

            for (int i = 0; i < samples2; i++)
            {
                double t = (double)i / sampleRate;
                double env = Math.Exp(-4.5 * t) * Math.Min(1.0, i / 200.0);
                double val = Math.Sin(2.0 * Math.PI * freq2 * t) * env * 0.4;
                buffer[samples1 + i] = (short)(val * short.MaxValue);
            }

            using (var ms = new MemoryStream())
            using (var bw = new BinaryWriter(ms))
            {
                int dataBytes = totalSamples * 2;
                bw.Write(new[] { 'R', 'I', 'F', 'F' });
                bw.Write(36 + dataBytes);
                bw.Write(new[] { 'W', 'A', 'V', 'E' });
                bw.Write(new[] { 'f', 'm', 't', ' ' });
                bw.Write(16);
                bw.Write((short)1); // PCM
                bw.Write((short)1); // Mono
                bw.Write(sampleRate);
                bw.Write(sampleRate * 2);
                bw.Write((short)2);
                bw.Write((short)16);
                bw.Write(new[] { 'd', 'a', 't', 'a' });
                bw.Write(dataBytes);

                for (int i = 0; i < totalSamples; i++)
                {
                    bw.Write(buffer[i]);
                }

                return ms.ToArray();
            }
        }

        public void Dispose()
        {
            if (_synth != null)
            {
                _synth.Dispose();
            }
        }
    }
}

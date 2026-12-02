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
                        if (playChime && _chimeWav != null)
                        {
                            using (var ms = new MemoryStream(_chimeWav))
                            using (var player = new SoundPlayer(ms))
                            {
                                player.PlaySync();
                            }
                        }

                        if (speakVoice)
                        {
                            string spokenAmount = FormatAmountForSpeech(amount);
                            string text = string.IsNullOrWhiteSpace(template)
                                ? "Transferencia de " + spokenAmount
                                : template.Replace("{monto}", spokenAmount);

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

        public static string FormatAmountForSpeech(decimal amount)
        {
            decimal rounded = Math.Round(amount, 2);
            long whole = (long)Math.Truncate(rounded);
            int cents = (int)Math.Round((rounded - whole) * 100);

            if (cents == 0)
            {
                return whole.ToString(CultureInfo.InvariantCulture) + " pesos";
            }
            return whole.ToString(CultureInfo.InvariantCulture) + " pesos con " + cents.ToString(CultureInfo.InvariantCulture) + " centavos";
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
            const double duration1 = 0.13;
            const double duration2 = 0.24;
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

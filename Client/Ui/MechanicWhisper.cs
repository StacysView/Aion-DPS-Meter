using System.IO;
using Whisper.net;
using Whisper.net.Ggml;

namespace AionDPS.Ui;

/// <summary>
/// The precise recognizer of the mechanic notes (Stacy, 2026-12-13: « pour les prochains boss, une autre reconnaissance vocale plus accurate »):
/// Whisper (whisper.cpp through Whisper.net, MIT), offline, on this PC. The Windows recognizer still finds where a phrase starts and ends; Whisper
/// writes it down, any word at all, so a new boss's mechanics can be named before they are in <see cref="MechanicVocabulary"/>. The model
/// (large-v3-turbo, 5-bit, about 550 MB) is fetched once from Hugging Face (ggerganov/whisper.cpp) into the meter's data folder, the first
/// time the developer mode's voice notes are on. Never on the UI thread; one phrase at a time; nothing here may end the meter.
/// </summary>
public static class MechanicWhisper
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static WhisperFactory? _factory;
    private static WhisperProcessor? _processor;
    private static Task<bool>? _loading;

    public static string ModelPath => Path.Combine(AppDataFolder.Path, "whisper", "ggml-large-v3-turbo-q5_0.bin");

    /// <summary>The names said most, so Whisper spells them as they are written in the game.</summary>
    private const string Prompt = "Ludra, Zikel, Draupnir, Bingo, shugo, croix, vague de droite à gauche, pizza, orbes, météores, crachat de feu, sortir de la zone, couleur, tornades, boss au nord, Bargott, Ketu, spin, tourbillon, tourniquet, Draupnir bleu, Draupnir mauve, donut, mur, diamant, dodge, flaque, bulle ciblée, zones mauves, bumper, esquive, intérieur extérieur, 5 Draupnir, double attaque linéaire, âmes, tourniquet inversé, lien puis bulle, blade, lame, pilier, poteau, pluie de poison, œufs, spawn des adds, coup de queue, combo, double charge, triple slam, puis cac.";

    public static string? Error { get; private set; }

    public static bool Ready => _processor is not null;

    /// <summary>Fetches the model when it is missing, then loads it (once; later calls wait for the same work).</summary>
    public static Task<bool> PrepareAsync() => _loading ??= Task.Run(LoadAsync);

    private static async Task<bool> LoadAsync()
    {
        try
        {
            if (!File.Exists(ModelPath))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(ModelPath)!);
                string part = ModelPath + ".part";
                await using (Stream model = await WhisperGgmlDownloader.Default.GetGgmlModelAsync(GgmlType.LargeV3Turbo, QuantizationType.Q5_0))
                await using (FileStream file = File.Create(part))
                {
                    await model.CopyToAsync(file);
                }

                File.Move(part, ModelPath, overwrite: true);
            }

            _factory = WhisperFactory.FromPath(ModelPath);
            _processor = _factory.CreateBuilder().WithLanguage("fr").WithPrompt(Prompt).Build();
            Error = null;
            return true;
        }
        catch (Exception e)
        {
            Error = e.Message;
            _loading = null; // tried again next time
            return false;
        }
    }

    /// <summary>The words of a phrase (a 16 kHz mono .wav, as the Windows recognizer gives it), or null when Whisper is not there or heard nothing.</summary>
    public static async Task<string?> TranscribeAsync(byte[] wav)
    {
        if (_processor is not { } processor)
        {
            return null;
        }

        await Gate.WaitAsync();
        try
        {
            using var stream = new MemoryStream(Padded(wav));
            var parts = new List<string>();
            await foreach (SegmentData segment in processor.ProcessAsync(stream))
            {
                parts.Add(segment.Text.Trim());
            }

            string text = string.Join(" ", parts).Trim();
            return Junk(text) ? null : text;
        }
        catch (Exception e)
        {
            Error = e.Message;
            return null;
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>
    /// The phrase with half a second of silence before and after: the Windows recognizer cuts it tight to the word, and Whisper then often hears
    /// nothing in a single short word (« boule », « nord », « shugo » came back empty in the 2026-12-13 test). 16-bit mono PCM, as it gives it;
    /// anything else is passed as it is.
    /// </summary>
    public static byte[] Padded(byte[] wav)
    {
        int data = -1;
        for (int i = 12; i + 8 <= wav.Length;)
        {
            int size = BitConverter.ToInt32(wav, i + 4);
            if (wav[i] == 'd' && wav[i + 1] == 'a' && wav[i + 2] == 't' && wav[i + 3] == 'a')
            {
                data = i;
                break;
            }

            i += 8 + size + (size & 1);
        }

        if (data < 0 || wav.Length < 44 || BitConverter.ToInt16(wav, 22) != 1 || BitConverter.ToInt16(wav, 34) != 16)
        {
            return wav;
        }

        int rate = BitConverter.ToInt32(wav, 24);
        int pad = rate / 2 * 2; // half a second of 16-bit samples
        int pcm = Math.Min(BitConverter.ToInt32(wav, data + 4), wav.Length - data - 8);
        var output = new byte[44 + pad + pcm + pad];
        Array.Copy(wav, 0, output, 0, 36);
        BitConverter.GetBytes(output.Length - 8).CopyTo(output, 4);
        BitConverter.GetBytes(16).CopyTo(output, 16); // a plain 16-byte format chunk
        "data"u8.ToArray().CopyTo(output, 36);
        BitConverter.GetBytes(pad + pcm + pad).CopyTo(output, 40);
        Array.Copy(wav, data + 8, output, 44 + pad, pcm);
        return output;
    }

    /// <summary>What Whisper writes on silence or noise ("Sous-titres réalisés par…", "Merci.", music marks): not a phrase.</summary>
    public static bool Junk(string text)
    {
        string t = text.Trim().Trim('.', '!', '?', '…', ' ').ToLowerInvariant();
        return t.Length == 0 || t.StartsWith('[') || t.StartsWith('(') || t.StartsWith('♪') || t.Contains("sous-titr") || t.Contains("amara.org")
            || t is "merci" or "merci beaucoup" or "au revoir";
    }
}

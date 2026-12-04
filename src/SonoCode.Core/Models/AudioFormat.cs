namespace SonoCode.Core.Models;

public enum AudioFormat : byte
{
    Unknown = 0,
    M4aAac = 1,
    Mp3 = 2,
    Wav = 3,
    Ogg = 4
}

public static class AudioFormatExtensions
{
    public static string ToFileExtension(this AudioFormat format) => format switch
    {
        AudioFormat.M4aAac => ".m4a",
        AudioFormat.Mp3 => ".mp3",
        AudioFormat.Wav => ".wav",
        AudioFormat.Ogg => ".ogg",
        _ => ".bin"
    };

    public static AudioFormat FromFileName(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
            return AudioFormat.Unknown;

        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        return ext switch
        {
            ".m4a" or ".aac" or ".mp4" => AudioFormat.M4aAac,
            ".mp3" => AudioFormat.Mp3,
            ".wav" => AudioFormat.Wav,
            ".ogg" or ".opus" => AudioFormat.Ogg,
            _ => AudioFormat.Unknown
        };
    }
}

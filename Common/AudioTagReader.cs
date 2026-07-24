namespace KACL.Common;

/// <summary>
/// Reads Title/Artist from a track's ID3 (or other container) tags via
/// TagLibSharp, for dead-air/jingle rotation where there's no DB row to get
/// real metadata from otherwise. Never throws — corrupt/unsupported files
/// just yield (null, null), and callers fall back to the filename.
/// </summary>
public static class AudioTagReader {
  public static (string? Title, string? Artist) Read(string path) {
    try {
      using var file = TagLib.File.Create(path);
      var title = string.IsNullOrWhiteSpace(file.Tag.Title) ? null : file.Tag.Title.Trim();
      var artist = string.IsNullOrWhiteSpace(file.Tag.FirstPerformer) ? null : file.Tag.FirstPerformer.Trim();
      return (title, artist);
    } catch {
      return (null, null);
    }
  }
}

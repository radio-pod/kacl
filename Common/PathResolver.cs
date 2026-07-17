namespace FerglieSoap.Common;

public static class PathResolver {
  public static string Resolve(string contentRootPath, string value) {
    if (string.IsNullOrWhiteSpace(value)) {
      return contentRootPath;
    }

    return Path.IsPathRooted(value)
      ? Path.GetFullPath(value)
      : Path.GetFullPath(Path.Combine(contentRootPath, value));
  }
}

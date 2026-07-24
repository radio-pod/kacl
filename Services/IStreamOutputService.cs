using KACL.Models;

namespace KACL.Services;

public interface IStreamOutputService {
  StreamStatusSnapshot GetStatus();
}

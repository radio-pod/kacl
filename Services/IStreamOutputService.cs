using FerglieSoap.Models;

namespace FerglieSoap.Services;

public interface IStreamOutputService
{
    StreamStatusSnapshot GetStatus();
}

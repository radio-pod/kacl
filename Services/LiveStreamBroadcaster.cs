using System.Collections.Concurrent;
using System.Threading.Channels;

namespace KACL.Services;

/// <summary>
/// Fans a single continuous encoded byte stream out to any number of
/// simultaneously-connected HTTP listeners — the one job Icecast used to do.
/// A slow listener drops frames (bounded channel, DropOldest) rather than
/// stalling the encoder or other listeners.
/// </summary>
public sealed class LiveStreamBroadcaster {
  private readonly ConcurrentDictionary<Guid, Channel<byte[]>> _listeners = new();

  public int ListenerCount => _listeners.Count;

  public (Guid Id, ChannelReader<byte[]> Reader) Subscribe() {
    var channel = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(64) {
      FullMode = BoundedChannelFullMode.DropOldest,
      SingleReader = true,
      SingleWriter = true,
    });

    var id = Guid.NewGuid();
    _listeners[id] = channel;
    return (id, channel.Reader);
  }

  public void Unsubscribe(Guid id) {
    if (_listeners.TryRemove(id, out var channel)) {
      channel.Writer.TryComplete();
    }
  }

  public void Publish(byte[] chunk) {
    foreach (var channel in _listeners.Values) {
      channel.Writer.TryWrite(chunk);
    }
  }
}

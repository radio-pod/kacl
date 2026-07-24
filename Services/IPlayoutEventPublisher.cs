namespace KACL.Services;

public interface IPlayoutEventPublisher {
  Task PublishAsync(string eventType, object payload, CancellationToken cancellationToken);
}

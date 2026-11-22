using Banking_Multi_Agent_Assistant.Models;

namespace Banking_Multi_Agent_Assistant.Services;

public sealed class AuditAgent(IAuditRepository auditRepository) : IAuditAgent
{
    public Task RecordCompletionAsync(
        AssistantIdentity owner,
        AssistantAnswer answer,
        CancellationToken cancellationToken) =>
        auditRepository.SaveQueryAsync(owner, answer, cancellationToken);
}

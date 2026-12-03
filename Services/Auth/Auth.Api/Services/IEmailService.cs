namespace Auth.Api.Services;

public interface IEmailService
{
    Task SendEmailConfirmationAsync(string email, string userId, string token, CancellationToken cancellationToken = default);
    Task SendPasswordResetAsync(string email, string token, CancellationToken cancellationToken = default);
}

public sealed class MockEmailService(ILogger<MockEmailService> logger) : IEmailService
{
    public Task SendEmailConfirmationAsync(string email, string userId, string token, CancellationToken cancellationToken = default)
    {
        logger.LogInformation(
            "[DEV MOCK EMAIL] Email confirmation queued for Email={Email}, UserId={UserId}, Token={Token}",
            email, userId, token);
        return Task.CompletedTask;
    }

    public Task SendPasswordResetAsync(string email, string token, CancellationToken cancellationToken = default)
    {
        logger.LogInformation(
            "[DEV MOCK EMAIL] Password reset queued for Email={Email}, Token={Token}",
            email, token);
        return Task.CompletedTask;
    }
}

public sealed class NoOpProductionEmailService(ILogger<NoOpProductionEmailService> logger) : IEmailService
{
    public Task SendEmailConfirmationAsync(string email, string userId, string token, CancellationToken cancellationToken = default)
    {
        logger.LogWarning("No SMTP/email provider is configured; email confirmation for UserId={UserId} was not sent.", userId);
        return Task.CompletedTask;
    }

    public Task SendPasswordResetAsync(string email, string token, CancellationToken cancellationToken = default)
    {
        logger.LogWarning("No SMTP/email provider is configured; password reset email was not sent.");
        return Task.CompletedTask;
    }
}

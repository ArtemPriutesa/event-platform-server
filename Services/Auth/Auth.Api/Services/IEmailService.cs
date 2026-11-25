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
        var encodedToken = Uri.EscapeDataString(token);
        var link = $"/auth/verify-email?userId={Uri.EscapeDataString(userId)}&token={encodedToken}";
        logger.LogInformation(
            "[MOCK EMAIL] Email confirmation for {Email}. UserId={UserId}, Token={Token}, Link={Link}",
            email, userId, token, link);
        return Task.CompletedTask;
    }

    public Task SendPasswordResetAsync(string email, string token, CancellationToken cancellationToken = default)
    {
        var encodedToken = Uri.EscapeDataString(token);
        var link = $"/auth/reset-password?email={Uri.EscapeDataString(email)}&token={encodedToken}";
        logger.LogInformation(
            "[MOCK EMAIL] Password reset for {Email}. Token={Token}, Link={Link}",
            email, token, link);
        return Task.CompletedTask;
    }
}

using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Auth.Api.Contracts;
using Auth.Api.Domain;
using Auth.Api.Persistence;
using Auth.Api.Services;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Auth.Api.Controllers;

[ApiController]
[Route("auth")]
public sealed class AuthController(
    UserManager<ApplicationUser> userManager,
    SignInManager<ApplicationUser> signInManager,
    ApplicationDbContext dbContext,
    IJwtTokenService jwtTokenService,
    IEmailService emailService,
    IOptions<IdentityOptions> identityOptions,
    ILogger<AuthController> logger) : ControllerBase
{
    private const string RefreshCookieName = "refreshToken";

    private bool RequireConfirmedEmail => identityOptions.Value.SignIn.RequireConfirmedEmail;

    [AllowAnonymous]
    [HttpPost("register")]
    [ProducesResponseType(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Register(
        RegisterRequest request,
        [FromServices] IValidator<RegisterRequest> validator,
        CancellationToken cancellationToken)
    {
        var validation = await validator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            return ToValidationProblem(validation);
        }

        if (await userManager.FindByEmailAsync(request.Email) is not null)
        {
            return Problem(
                title: "Email already registered",
                detail: "A user with this email address already exists.",
                statusCode: StatusCodes.Status409Conflict);
        }

        if (await userManager.FindByNameAsync(request.UserName) is not null)
        {
            return Problem(
                title: "Username already taken",
                detail: "A user with this username already exists.",
                statusCode: StatusCodes.Status409Conflict);
        }

        var user = new ApplicationUser
        {
            UserName = request.UserName,
            Email = request.Email,
            EmailConfirmed = !RequireConfirmedEmail
        };

        var createResult = await userManager.CreateAsync(user, request.Password);
        if (!createResult.Succeeded)
        {
            return ToIdentityValidationProblem(createResult);
        }

        await userManager.AddToRoleAsync(user, "User");

        if (RequireConfirmedEmail)
        {
            var confirmationToken = await userManager.GenerateEmailConfirmationTokenAsync(user);
            await emailService.SendEmailConfirmationAsync(user.Email!, user.Id, confirmationToken, cancellationToken);
        }

        return Created(string.Empty, new
        {
            user.Id,
            user.UserName,
            user.Email,
            Message = RequireConfirmedEmail
                ? "Registration successful. Please confirm your email address before logging in."
                : "Registration successful. You can now sign in."
        });
    }

    [AllowAnonymous]
    [HttpPost("login")]
    [ProducesResponseType<AuthResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<AuthResponse>> Login(
        LoginRequest request,
        [FromServices] IValidator<LoginRequest> validator,
        CancellationToken cancellationToken)
    {
        var validation = await validator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            return ToValidationProblem(validation);
        }

        var user = await userManager.FindByEmailAsync(request.EmailOrUserName)
            ?? await userManager.FindByNameAsync(request.EmailOrUserName);

        if (user is null)
        {
            logger.LogWarning("Login failed: user not found for identifier.");
            return Problem(
                title: "Invalid credentials",
                detail: "Invalid username/email or password.",
                statusCode: StatusCodes.Status401Unauthorized);
        }

        var signInResult = await signInManager.CheckPasswordSignInAsync(user, request.Password, lockoutOnFailure: true);
        if (signInResult.IsLockedOut)
        {
            logger.LogWarning("Login rejected: account locked for UserId={UserId}.", user.Id);
            return Problem(
                title: "Account locked",
                detail: "Too many failed login attempts. Your account is temporarily locked.",
                statusCode: StatusCodes.Status403Forbidden);
        }

        if (signInResult.IsNotAllowed)
        {
            var isPasswordValid = await userManager.CheckPasswordAsync(user, request.Password);
            if (isPasswordValid && RequireConfirmedEmail && !user.EmailConfirmed)
            {
                logger.LogWarning("Login rejected: email not confirmed for UserId={UserId}.", user.Id);
                return Problem(
                    title: "Email not confirmed",
                    detail: "Your email address has not been confirmed. Please verify your email before logging in.",
                    statusCode: StatusCodes.Status403Forbidden);
            }

            logger.LogWarning("Login rejected: sign-in not allowed for UserId={UserId}.", user.Id);
            return Problem(
                title: "Invalid credentials",
                detail: "Invalid username/email or password.",
                statusCode: StatusCodes.Status401Unauthorized);
        }

        if (!signInResult.Succeeded)
        {
            logger.LogWarning("Login failed: invalid password for UserId={UserId}.", user.Id);
            return Problem(
                title: "Invalid credentials",
                detail: "Invalid username/email or password.",
                statusCode: StatusCodes.Status401Unauthorized);
        }

        if (RequireConfirmedEmail && !user.EmailConfirmed)
        {
            logger.LogWarning("Login rejected: email not confirmed for UserId={UserId}.", user.Id);
            return Problem(
                title: "Email not confirmed",
                detail: "Your email address has not been confirmed. Please verify your email before logging in.",
                statusCode: StatusCodes.Status403Forbidden);
        }

        var roles = await userManager.GetRolesAsync(user);
        var accessToken = jwtTokenService.GenerateAccessToken(user, roles);
        var expiresAt = DateTimeOffset.UtcNow.AddMinutes(jwtTokenService.AccessTokenMinutes);

        var rawRefreshToken = jwtTokenService.GenerateRefreshToken();
        var refreshExpiresAt = DateTimeOffset.UtcNow.AddDays(jwtTokenService.RefreshTokenDays);

        dbContext.RefreshTokens.Add(new RefreshToken
        {
            UserId = user.Id,
            TokenHash = jwtTokenService.HashToken(rawRefreshToken),
            CreatedAt = DateTimeOffset.UtcNow,
            ExpiresAt = refreshExpiresAt,
            CreatedByIp = GetClientIp()
        });
        await dbContext.SaveChangesAsync(cancellationToken);

        SetRefreshTokenCookie(rawRefreshToken, refreshExpiresAt);

        return Ok(new AuthResponse(accessToken, expiresAt));
    }

    [AllowAnonymous]
    [HttpPost("refresh-token")]
    [ProducesResponseType<AuthResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<AuthResponse>> RefreshToken(CancellationToken cancellationToken)
    {
        var rawToken = Request.Cookies[RefreshCookieName];
        if (string.IsNullOrWhiteSpace(rawToken))
        {
            return Problem(
                title: "Missing refresh token",
                detail: "Refresh token cookie was not provided.",
                statusCode: StatusCodes.Status401Unauthorized);
        }

        var tokenHash = jwtTokenService.HashToken(rawToken);
        var storedToken = await dbContext.RefreshTokens
            .Include(x => x.User)
            .FirstOrDefaultAsync(x => x.TokenHash == tokenHash, cancellationToken);

        if (storedToken is null)
        {
            return Problem(
                title: "Invalid refresh token",
                detail: "The refresh token is invalid.",
                statusCode: StatusCodes.Status401Unauthorized);
        }

        if (storedToken.IsRevoked)
        {
            // Reuse of a revoked token indicates potential token theft: revoke the entire active chain.
            var now = DateTimeOffset.UtcNow;
            await dbContext.RefreshTokens
                .Where(x => x.UserId == storedToken.UserId && x.RevokedAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, now), cancellationToken);

            DeleteRefreshTokenCookie();
            return Problem(
                title: "Refresh token reuse detected",
                detail: "This refresh token has already been revoked. All active sessions have been terminated.",
                statusCode: StatusCodes.Status401Unauthorized);
        }

        if (storedToken.IsExpired)
        {
            return Problem(
                title: "Refresh token expired",
                detail: "The refresh token has expired. Please log in again.",
                statusCode: StatusCodes.Status401Unauthorized);
        }

        if ((RequireConfirmedEmail && !storedToken.User.EmailConfirmed) || await userManager.IsLockedOutAsync(storedToken.User))
        {
            DeleteRefreshTokenCookie();
            return Problem(
                title: "Account unavailable",
                detail: "Account is locked or email is not confirmed.",
                statusCode: StatusCodes.Status403Forbidden);
        }

        var newRawRefreshToken = jwtTokenService.GenerateRefreshToken();
        var newHash = jwtTokenService.HashToken(newRawRefreshToken);
        var rotatedAt = DateTimeOffset.UtcNow;
        var refreshExpiresAt = rotatedAt.AddDays(jwtTokenService.RefreshTokenDays);

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        var updatedRows = await dbContext.RefreshTokens
            .Where(x => x.Id == storedToken.Id && x.RevokedAt == null)
            .ExecuteUpdateAsync(
                s => s.SetProperty(x => x.RevokedAt, rotatedAt)
                      .SetProperty(x => x.ReplacedByTokenHash, newHash),
                cancellationToken);

        if (updatedRows == 0)
        {
            await dbContext.RefreshTokens
                .Where(x => x.UserId == storedToken.UserId && x.RevokedAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, rotatedAt), cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            DeleteRefreshTokenCookie();
            return Problem(
                title: "Refresh token reuse detected",
                detail: "This refresh token has already been used. All active sessions have been terminated.",
                statusCode: StatusCodes.Status401Unauthorized);
        }

        dbContext.RefreshTokens.Add(new RefreshToken
        {
            UserId = storedToken.UserId,
            TokenHash = newHash,
            CreatedAt = rotatedAt,
            ExpiresAt = refreshExpiresAt,
            CreatedByIp = GetClientIp()
        });
        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        var roles = await userManager.GetRolesAsync(storedToken.User);
        var accessToken = jwtTokenService.GenerateAccessToken(storedToken.User, roles);
        var accessExpiresAt = DateTimeOffset.UtcNow.AddMinutes(jwtTokenService.AccessTokenMinutes);

        SetRefreshTokenCookie(newRawRefreshToken, refreshExpiresAt);

        return Ok(new AuthResponse(accessToken, accessExpiresAt));
    }

    [Authorize]
    [HttpPost("revoke-token")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> RevokeToken(
        [FromBody] RevokeTokenRequest? request,
        CancellationToken cancellationToken)
    {
        var rawToken = !string.IsNullOrWhiteSpace(request?.RefreshToken)
            ? request.RefreshToken
            : Request.Cookies[RefreshCookieName];

        if (string.IsNullOrWhiteSpace(rawToken))
        {
            return Problem(
                title: "Token required",
                detail: "Provide a refresh token in the request body or cookie.",
                statusCode: StatusCodes.Status400BadRequest);
        }

        var tokenHash = jwtTokenService.HashToken(rawToken);
        var storedToken = await dbContext.RefreshTokens
            .FirstOrDefaultAsync(x => x.TokenHash == tokenHash, cancellationToken);

        if (storedToken is null)
        {
            return Problem(
                title: "Token not found",
                detail: "The specified refresh token was not found.",
                statusCode: StatusCodes.Status404NotFound);
        }

        var currentUserId = GetCurrentUserId();
        if (!User.IsInRole("Admin") && !string.Equals(storedToken.UserId, currentUserId, StringComparison.Ordinal))
        {
            return Forbid();
        }

        if (storedToken.IsActive)
        {
            storedToken.RevokedAt = DateTimeOffset.UtcNow;
            await dbContext.SaveChangesAsync(cancellationToken);
        }

        return Ok(new { Message = "Token revoked." });
    }

    [Authorize]
    [HttpPost("logout")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<IActionResult> Logout(CancellationToken cancellationToken)
    {
        var rawToken = Request.Cookies[RefreshCookieName];
        if (!string.IsNullOrWhiteSpace(rawToken))
        {
            var tokenHash = jwtTokenService.HashToken(rawToken);
            var storedToken = await dbContext.RefreshTokens
                .FirstOrDefaultAsync(x => x.TokenHash == tokenHash, cancellationToken);

            var currentUserId = GetCurrentUserId();
            if (storedToken is not null
                && storedToken.IsActive
                && (User.IsInRole("Admin") || string.Equals(storedToken.UserId, currentUserId, StringComparison.Ordinal)))
            {
                storedToken.RevokedAt = DateTimeOffset.UtcNow;
                await dbContext.SaveChangesAsync(cancellationToken);
            }
        }

        DeleteRefreshTokenCookie();
        return Ok(new { Message = "Logged out successfully." });
    }

    [AllowAnonymous]
    [HttpPost("verify-email")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> VerifyEmail(
        VerifyEmailRequest request,
        [FromServices] IValidator<VerifyEmailRequest> validator,
        CancellationToken cancellationToken)
    {
        var validation = await validator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            return ToValidationProblem(validation);
        }

        var user = await userManager.FindByIdAsync(request.UserId);
        if (user is null)
        {
            return Problem(
                title: "User not found",
                detail: "User does not exist.",
                statusCode: StatusCodes.Status404NotFound);
        }

        var result = await userManager.ConfirmEmailAsync(user, request.Token);
        if (!result.Succeeded)
        {
            return ToIdentityValidationProblem(result);
        }

        return Ok(new { Message = "Email confirmed successfully." });
    }

    [AllowAnonymous]
    [HttpPost("resend-verification")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ResendVerification(
        ResendVerificationRequest request,
        [FromServices] IValidator<ResendVerificationRequest> validator,
        CancellationToken cancellationToken)
    {
        var validation = await validator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            return ToValidationProblem(validation);
        }

        var user = await userManager.FindByEmailAsync(request.Email);
        if (user is not null && !user.EmailConfirmed)
        {
            var token = await userManager.GenerateEmailConfirmationTokenAsync(user);
            await emailService.SendEmailConfirmationAsync(user.Email!, user.Id, token, cancellationToken);
        }

        return Ok(new { Message = "If the email exists and is unconfirmed, a verification link has been sent." });
    }

    [AllowAnonymous]
    [HttpPost("forgot-password")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ForgotPassword(
        ForgotPasswordRequest request,
        [FromServices] IValidator<ForgotPasswordRequest> validator,
        CancellationToken cancellationToken)
    {
        var validation = await validator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            return ToValidationProblem(validation);
        }

        var user = await userManager.FindByEmailAsync(request.Email);
        if (user is not null && user.EmailConfirmed)
        {
            var token = await userManager.GeneratePasswordResetTokenAsync(user);
            await emailService.SendPasswordResetAsync(user.Email!, token, cancellationToken);
        }

        // Never disclose whether the email exists.
        return Ok(new { Message = "If an account with that email exists, a password reset link has been sent." });
    }

    [AllowAnonymous]
    [HttpPost("reset-password")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ResetPassword(
        ResetPasswordRequest request,
        [FromServices] IValidator<ResetPasswordRequest> validator,
        CancellationToken cancellationToken)
    {
        var validation = await validator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            return ToValidationProblem(validation);
        }

        var user = await userManager.FindByEmailAsync(request.Email);
        if (user is null)
        {
            return Problem(
                title: "Password reset failed",
                detail: "Invalid password reset request.",
                statusCode: StatusCodes.Status400BadRequest);
        }

        var result = await userManager.ResetPasswordAsync(user, request.Token, request.NewPassword);
        if (!result.Succeeded)
        {
            return ToIdentityValidationProblem(result);
        }

        var now = DateTimeOffset.UtcNow;
        await dbContext.RefreshTokens
            .Where(x => x.UserId == user.Id && x.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, now), cancellationToken);

        return Ok(new { Message = "Password has been reset and all active sessions have been revoked." });
    }

    [Authorize]
    [HttpPost("change-password")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> ChangePassword(
        ChangePasswordRequest request,
        [FromServices] IValidator<ChangePasswordRequest> validator,
        CancellationToken cancellationToken)
    {
        var validation = await validator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            return ToValidationProblem(validation);
        }

        var userId = GetCurrentUserId();
        var user = userId is null ? null : await userManager.FindByIdAsync(userId);
        if (user is null)
        {
            return Unauthorized();
        }

        var result = await userManager.ChangePasswordAsync(user, request.CurrentPassword, request.NewPassword);
        if (!result.Succeeded)
        {
            return ToIdentityValidationProblem(result);
        }

        var now = DateTimeOffset.UtcNow;
        await dbContext.RefreshTokens
            .Where(x => x.UserId == user.Id && x.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, now), cancellationToken);
        DeleteRefreshTokenCookie();

        return Ok(new { Message = "Password changed successfully. All active sessions have been revoked." });
    }

    private CookieOptions BuildRefreshCookieOptions(DateTimeOffset? expiresAt = null)
        => new()
        {
            HttpOnly = true,
            Secure = Request.IsHttps,
            SameSite = SameSiteMode.Lax,
            Expires = expiresAt,
            IsEssential = true
        };

    private void SetRefreshTokenCookie(string token, DateTimeOffset expiresAt)
        => Response.Cookies.Append(RefreshCookieName, token, BuildRefreshCookieOptions(expiresAt));

    private void DeleteRefreshTokenCookie()
        => Response.Cookies.Delete(RefreshCookieName, BuildRefreshCookieOptions());

    private string? GetCurrentUserId()
        => User.FindFirstValue(JwtRegisteredClaimNames.Sub) ?? User.FindFirstValue(ClaimTypes.NameIdentifier);

    private string? GetClientIp()
        => HttpContext.Connection.RemoteIpAddress?.ToString();

    private ActionResult ToValidationProblem(ValidationResult validation)
    {
        var errors = validation.Errors
            .GroupBy(e => e.PropertyName)
            .ToDictionary(g => g.Key, g => g.Select(e => e.ErrorMessage).ToArray());
        return ValidationProblem(new ValidationProblemDetails(errors));
    }

    private ActionResult ToIdentityValidationProblem(IdentityResult result)
    {
        var errors = result.Errors
            .GroupBy(e => e.Code)
            .ToDictionary(g => g.Key, g => g.Select(e => e.Description).ToArray());
        return ValidationProblem(new ValidationProblemDetails(errors));
    }
}

using Duende.IdentityServer.Events;
using Duende.IdentityServer.Extensions;
using Duende.IdentityServer.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Auth.Api.Domain;

namespace Platform.IdentityServer.Quickstart.Account;

[SecurityHeaders]
[AllowAnonymous]
public class AccountController(
    SignInManager<ApplicationUser> signInManager,
    UserManager<ApplicationUser> userManager,
    IIdentityServerInteractionService interaction,
    IEventService events) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Login(string? returnUrl)
    {
        var context = await interaction.GetAuthorizationContextAsync(returnUrl);
        return View(new LoginViewModel { ReturnUrl = returnUrl, Username = context?.LoginHint });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Login(LoginInputModel model)
    {
        var context = await interaction.GetAuthorizationContextAsync(model.ReturnUrl);
        if (ModelState.IsValid)
        {
            var user = await userManager.FindByEmailAsync(model.Username)
                       ?? await userManager.FindByNameAsync(model.Username);
            if (user != null)
            {
                var result = await signInManager.PasswordSignInAsync(user, model.Password, model.RememberLogin, lockoutOnFailure: true);
                if (result.Succeeded)
                {
                    await events.RaiseAsync(new UserLoginSuccessEvent(user.UserName, user.Id, user.UserName, clientId: context?.Client.ClientId));
                    if (context != null)
                        return Redirect(model.ReturnUrl!);
                    if (Url.IsLocalUrl(model.ReturnUrl))
                        return Redirect(model.ReturnUrl!);
                    return Redirect("~/");
                }
            }
            await events.RaiseAsync(new UserLoginFailureEvent(model.Username, "invalid credentials", clientId: context?.Client.ClientId));
            ModelState.AddModelError(string.Empty, "Invalid username or password");
        }
        return View(new LoginViewModel { ReturnUrl = model.ReturnUrl, Username = model.Username });
    }

    [HttpGet]
    public async Task<IActionResult> Logout(string? logoutId)
    {
        if (string.IsNullOrWhiteSpace(logoutId))
        {
            return BadRequest("POST with anti-forgery token is required to log out.");
        }

        var logout = await interaction.GetLogoutContextAsync(logoutId);
        if (logout is null || logout.ShowSignoutPrompt)
        {
            return BadRequest("Valid OIDC logout context is required.");
        }

        await signInManager.SignOutAsync();
        return logout.PostLogoutRedirectUri != null
            ? Redirect(logout.PostLogoutRedirectUri)
            : Redirect("~/");
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> LogoutPost(string? logoutId)
    {
        var logout = await interaction.GetLogoutContextAsync(logoutId);
        await signInManager.SignOutAsync();
        return logout?.PostLogoutRedirectUri != null
            ? Redirect(logout.PostLogoutRedirectUri)
            : Redirect("~/");
    }
}

public class LoginViewModel
{
    public string? ReturnUrl { get; set; }
    public string? Username { get; set; }
}

public class LoginInputModel
{
    [System.ComponentModel.DataAnnotations.Required]
    public string Username { get; set; } = "";
    [System.ComponentModel.DataAnnotations.Required]
    [System.ComponentModel.DataAnnotations.DataType(System.ComponentModel.DataAnnotations.DataType.Password)]
    public string Password { get; set; } = "";
    public bool RememberLogin { get; set; }
    public string? ReturnUrl { get; set; }
}

public class SecurityHeadersAttribute : Microsoft.AspNetCore.Mvc.Filters.ActionFilterAttribute
{
    public override void OnResultExecuting(Microsoft.AspNetCore.Mvc.Filters.ResultExecutingContext context)
    {
        var result = context.Result;
        if (result is ViewResult)
        {
            context.HttpContext.Response.Headers.XContentTypeOptions = "nosniff";
            context.HttpContext.Response.Headers.XFrameOptions = "SAMEORIGIN";
            context.HttpContext.Response.Headers.ContentSecurityPolicy = "default-src 'self'; style-src 'self' 'unsafe-inline'; frame-ancestors 'none'; object-src 'none'";
            context.HttpContext.Response.Headers["Referrer-Policy"] = "no-referrer";
        }
    }
}

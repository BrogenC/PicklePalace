using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using PicklePalace.Data;
using PicklePalace.Models;

namespace PicklePalace.Controllers;

public class AppController(ApplicationDbContext dbContext, SqlFileQueryService sql) : Controller
{
    private readonly PasswordHasher<object> passwordHasher = new();

    public async Task<IActionResult> Index()
    {
        await CleanupExpiredMatchesAsync();
        var now = DateTime.UtcNow;

        var casualMatches = await dbContext.Matches
            .Include(m => m.Court)
            .Include(m => m.MatchUsers)
            .Where(m => m.MatchTime >= now && m.MatchType == "casual")
            .OrderBy(m => m.MatchTime)
            .Take(4)
            .ToListAsync();

        var tournamentMatches = await dbContext.Matches
            .Include(m => m.Court)
            .Include(m => m.MatchUsers)
            .Where(m => m.MatchTime >= now && m.MatchType == "tournament")
            .OrderBy(m => m.MatchTime)
            .Take(4)
            .ToListAsync();

        foreach (var match in casualMatches.Concat(tournamentMatches))
        {
            match.Participants = await sql.QueryParticipantsAsync(
                "app.sql",
                "match_player_cards",
                new Dictionary<string, object?>
                {
                    ["match_id"] = match.MatchId
                });
        }

        var model = new HomePageModel
        {
            CourtCount = await dbContext.Courts.CountAsync(),
            MatchCount = await dbContext.Matches.CountAsync(),
            CasualMatchCount = await dbContext.Matches.CountAsync(m => m.MatchType == "casual"),
            TournamentMatchCount = await dbContext.Matches.CountAsync(m => m.MatchType == "tournament"),
            FeaturedCourts = await dbContext.Courts.OrderBy(c => c.CourtName).Take(3).ToListAsync(),
            CasualMatches = casualMatches,
            TournamentMatches = tournamentMatches
        };

        return View(model);
    }

    public async Task<IActionResult> Matches(string? type = null, long? editId = null)
    {
        await CleanupExpiredMatchesAsync();
        return View(await BuildMatchesPageAsync(new MatchFormModel(), type, editId));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> JoinMatch(long matchId, string? type = null)
    {
        await CleanupExpiredMatchesAsync();
        if (!(User.Identity?.IsAuthenticated ?? false))
        {
            TempData["AuthMessage"] = "Log in before signing up for a match.";
            return RedirectToAction(nameof(Login));
        }

        var userIdValue = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!long.TryParse(userIdValue, out var userId))
        {
            TempData["StatusMessage"] = "Your account could not be resolved.";
            return RedirectToAction(nameof(Matches), new { type });
        }

        var matchExists = await dbContext.Matches.AnyAsync(m => m.MatchId == matchId);
        if (!matchExists)
        {
            TempData["StatusMessage"] = "That match no longer exists.";
            return RedirectToAction(nameof(Matches), new { type });
        }

        var alreadyJoined = await sql.ExecuteScalarLongAsync(
            "app.sql",
            "match_user_exists",
            new Dictionary<string, object?>
            {
                ["match_id"] = matchId,
                ["user_id"] = userId
            });

        if (alreadyJoined > 0)
        {
            TempData["StatusMessage"] = "You are already signed up for that match.";
            return RedirectToAction(nameof(Matches), new { type });
        }

        await sql.ExecuteNonQueryAsync(
            "app.sql",
            "match_join_user",
            new Dictionary<string, object?>
            {
                ["match_id"] = matchId,
                ["user_id"] = userId
            });

        TempData["StatusMessage"] = "You joined the match.";
        return Redirect(BuildMatchesUrl(type, matchId));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> LeaveMatch(long matchId, string? type = null)
    {
        await CleanupExpiredMatchesAsync();
        if (!(User.Identity?.IsAuthenticated ?? false))
        {
            TempData["AuthMessage"] = "Log in before managing your match signups.";
            return RedirectToAction(nameof(Login));
        }

        var userId = GetCurrentUserId();
        if (userId is null)
        {
            TempData["StatusMessage"] = "Your account could not be resolved.";
            return RedirectToAction(nameof(Matches), new { type });
        }

        await sql.ExecuteNonQueryAsync(
            "app.sql",
            "match_leave_user",
            new Dictionary<string, object?>
            {
                ["match_id"] = matchId,
                ["user_id"] = userId.Value
            });

        TempData["StatusMessage"] = "You left the match.";
        return Redirect(BuildMatchesUrl(type, matchId));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateMatch(MatchFormModel form, string? type = null)
    {
        await CleanupExpiredMatchesAsync();
        if (!(User.Identity?.IsAuthenticated ?? false))
        {
            TempData["AuthMessage"] = "Log in before creating a match.";
            return RedirectToAction(nameof(Login));
        }

        var userId = GetCurrentUserId();
        if (userId is null)
        {
            TempData["StatusMessage"] = "Your account could not be resolved.";
            return RedirectToAction(nameof(Matches), new { type });
        }

        if (!await dbContext.Courts.AnyAsync(c => c.CourtId == form.CourtId))
        {
            ModelState.AddModelError(nameof(form.CourtId), "Choose a valid court.");
        }

        if (form.MatchType is not ("casual" or "tournament"))
        {
            ModelState.AddModelError(nameof(form.MatchType), "Match type must be casual or tournament.");
        }

        if (form.Players is not ("singles" or "doubles"))
        {
            ModelState.AddModelError(nameof(form.Players), "Players must be singles or doubles.");
        }

        if (!ModelState.IsValid)
        {
            return View("Matches", await BuildMatchesPageAsync(form, type));
        }

        dbContext.Matches.Add(new Match
        {
            MatchTime = NormalizeMatchTimeToUtc(form.MatchTime),
            CourtId = form.CourtId,
            CreatedByUserId = userId.Value,
            MatchType = form.MatchType,
            Players = form.Players,
            Details = string.IsNullOrWhiteSpace(form.Details) ? null : form.Details.Trim()
        });

        await dbContext.SaveChangesAsync();
        TempData["StatusMessage"] = "Match created.";
        return RedirectToAction(nameof(Matches), new { type });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdateMatch(long matchId, [Bind(Prefix = "EditForm")] MatchFormModel form, string? type = null)
    {
        await CleanupExpiredMatchesAsync();
        var match = await dbContext.Matches.FirstOrDefaultAsync(m => m.MatchId == matchId);
        if (match is null)
        {
            TempData["StatusMessage"] = "That match no longer exists.";
            return RedirectToAction(nameof(Matches), new { type });
        }

        if (!IsCurrentUserMatchCreator(match))
        {
            TempData["StatusMessage"] = "Only the match creator can update that match.";
            return Redirect(BuildMatchesUrl(type, matchId));
        }

        if (!await dbContext.Courts.AnyAsync(c => c.CourtId == form.CourtId))
        {
            ModelState.AddModelError(nameof(form.CourtId), "Choose a valid court.");
        }

        if (form.MatchType is not ("casual" or "tournament"))
        {
            ModelState.AddModelError(nameof(form.MatchType), "Match type must be casual or tournament.");
        }

        if (form.Players is not ("singles" or "doubles"))
        {
            ModelState.AddModelError(nameof(form.Players), "Players must be singles or doubles.");
        }

        if (!ModelState.IsValid)
        {
            return View("Matches", await BuildMatchesPageAsync(new MatchFormModel(), type, matchId, form));
        }

        match.MatchTime = NormalizeMatchTimeToUtc(form.MatchTime);
        match.CourtId = form.CourtId;
        match.MatchType = form.MatchType;
        match.Players = form.Players;
        match.Details = string.IsNullOrWhiteSpace(form.Details) ? null : form.Details.Trim();

        await dbContext.SaveChangesAsync();
        TempData["StatusMessage"] = "Match updated.";
        return Redirect(BuildMatchesUrl(match.MatchType, matchId));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteMatch(long matchId, string? type = null)
    {
        await CleanupExpiredMatchesAsync();
        var match = await dbContext.Matches.FirstOrDefaultAsync(m => m.MatchId == matchId);
        if (match is null)
        {
            TempData["StatusMessage"] = "That match no longer exists.";
            return RedirectToAction(nameof(Matches), new { type });
        }

        if (!IsCurrentUserMatchCreator(match))
        {
            TempData["StatusMessage"] = "Only the match creator can delete that match.";
            return Redirect(BuildMatchesUrl(type, matchId));
        }

        dbContext.Matches.Remove(match);
        await dbContext.SaveChangesAsync();
        TempData["StatusMessage"] = "Match deleted.";
        return RedirectToAction(nameof(Matches), new { type = match.MatchType });
    }

    public IActionResult Login()
    {
        return View("Auth", new AuthPageModel { IsSignUp = false });
    }

    public IActionResult SignUp()
    {
        return View("Auth", new AuthPageModel { IsSignUp = true });
    }

    public async Task<IActionResult> Profile()
    {
        if (!(User.Identity?.IsAuthenticated ?? false))
        {
            return RedirectToAction(nameof(Login));
        }

        var user = await GetCurrentUserAsync();
        if (user is null)
        {
            TempData["AuthMessage"] = "Log in again to manage your profile.";
            return RedirectToAction(nameof(Login));
        }

        return View(new ProfilePageModel
        {
            FirstName = user.FirstName ?? string.Empty,
            LastName = user.LastName,
            Email = user.Email,
            CurrentProfileImage = user.ProfileImage
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Login(AuthPageModel model)
    {
        model.IsSignUp = false;

        if (!TryValidateModel(model, nameof(AuthPageModel)) || string.IsNullOrWhiteSpace(model.Email) || string.IsNullOrWhiteSpace(model.Password))
        {
            return View("Auth", model);
        }

        var user = await sql.QueryUserAsync(
            "app.sql",
            "login_get_user_by_email",
            new Dictionary<string, object?> { ["email"] = model.Email.Trim().ToLowerInvariant() });

        if (user is null)
        {
            ModelState.AddModelError(string.Empty, "No account was found for that email.");
            return View("Auth", model);
        }

        var passwordResult = passwordHasher.VerifyHashedPassword(new object(), user.PasswordHash, model.Password);
        if (passwordResult == PasswordVerificationResult.Failed)
        {
            ModelState.AddModelError(string.Empty, "The password was incorrect.");
            return View("Auth", model);
        }

        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new(ClaimTypes.Name, string.IsNullOrWhiteSpace(user.FirstName) ? user.Email : user.FirstName),
            new(ClaimTypes.Email, user.Email)
        };

        await HttpContext.SignInAsync(
            CookieAuthenticationDefaults.AuthenticationScheme,
            new ClaimsPrincipal(new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme)));

        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SignUp(AuthPageModel model)
    {
        model.IsSignUp = true;

        if (string.IsNullOrWhiteSpace(model.FirstName))
        {
            ModelState.AddModelError(nameof(model.FirstName), "First name is required.");
        }

        if (string.IsNullOrWhiteSpace(model.Email))
        {
            ModelState.AddModelError(nameof(model.Email), "Email is required.");
        }

        if (string.IsNullOrWhiteSpace(model.Password) || model.Password.Length < 8)
        {
            ModelState.AddModelError(nameof(model.Password), "Password must be at least 8 characters.");
        }

        if (!ModelState.IsValid)
        {
            return View("Auth", model);
        }

        var email = model.Email.Trim().ToLowerInvariant();
        var profileImagePath = await SaveProfileImageAsync(model.ProfileImageUpload);
        var existingUsers = await sql.ExecuteScalarLongAsync(
            "app.sql",
            "signup_user_exists",
            new Dictionary<string, object?> { ["email"] = email });

        if (existingUsers > 0)
        {
            ModelState.AddModelError(nameof(model.Email), "That email is already registered.");
            return View("Auth", model);
        }

        var passwordHash = passwordHasher.HashPassword(new object(), model.Password);
        var rowsAffected = await sql.ExecuteNonQueryAsync(
            "app.sql",
            "signup_create_user",
            new Dictionary<string, object?>
            {
                ["first_name"] = model.FirstName.Trim(),
                ["last_name"] = string.IsNullOrWhiteSpace(model.LastName) ? DBNull.Value : model.LastName.Trim(),
                ["email"] = email,
                ["password_hash"] = passwordHash,
                ["profile_image"] = string.IsNullOrWhiteSpace(profileImagePath) ? DBNull.Value : profileImagePath
            });

        if (rowsAffected <= 0)
        {
            ModelState.AddModelError(string.Empty, "The account could not be created. Check db/app.sql.");
            return View("Auth", model);
        }

        TempData["AuthMessage"] = "Account created. You can log in now.";
        return RedirectToAction(nameof(Login));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Profile(ProfilePageModel model)
    {
        if (!(User.Identity?.IsAuthenticated ?? false))
        {
            return RedirectToAction(nameof(Login));
        }

        var currentUser = await GetCurrentUserAsync();
        if (currentUser is null)
        {
            TempData["AuthMessage"] = "Log in again to manage your profile.";
            return RedirectToAction(nameof(Login));
        }

        model.CurrentProfileImage = currentUser.ProfileImage;

        if (string.IsNullOrWhiteSpace(model.FirstName))
        {
            ModelState.AddModelError(nameof(model.FirstName), "First name is required.");
        }

        if (string.IsNullOrWhiteSpace(model.Email))
        {
            ModelState.AddModelError(nameof(model.Email), "Email is required.");
        }

        if (!ModelState.IsValid)
        {
            return View(model);
        }

        var email = model.Email.Trim().ToLowerInvariant();
        var emailCount = await sql.ExecuteScalarLongAsync(
            "app.sql",
            "profile_email_exists_other",
            new Dictionary<string, object?>
            {
                ["user_id"] = currentUser.Id,
                ["email"] = email
            });

        if (emailCount > 0)
        {
            ModelState.AddModelError(nameof(model.Email), "That email is already in use.");
            return View(model);
        }

        var profileImagePath = await SaveProfileImageAsync(model.ProfileImageUpload) ?? currentUser.ProfileImage;

        await sql.ExecuteNonQueryAsync(
            "app.sql",
            "profile_update_user",
            new Dictionary<string, object?>
            {
                ["user_id"] = currentUser.Id,
                ["first_name"] = model.FirstName.Trim(),
                ["last_name"] = string.IsNullOrWhiteSpace(model.LastName) ? DBNull.Value : model.LastName.Trim(),
                ["email"] = email,
                ["profile_image"] = string.IsNullOrWhiteSpace(profileImagePath) ? DBNull.Value : profileImagePath
            });

        await SignInUserAsync(currentUser.Id, model.FirstName.Trim(), email);
        TempData["StatusMessage"] = "Profile updated.";
        return RedirectToAction(nameof(Profile));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Logout()
    {
        await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return RedirectToAction(nameof(Login));
    }

    public IActionResult Error()
    {
        return Content("Something went wrong.");
    }

    private async Task<MatchesPageModel> BuildMatchesPageAsync(MatchFormModel form, string? type, long? editId = null, MatchFormModel? editForm = null)
    {
        var query = dbContext.Matches
            .Include(m => m.Court)
            .Include(m => m.MatchUsers)
            .AsQueryable();

        if (!string.IsNullOrWhiteSpace(type))
        {
            query = query.Where(m => m.MatchType == type);
        }

        var matches = await query.OrderBy(m => m.MatchTime).ToListAsync();
        var currentUserId = GetCurrentUserId();

        foreach (var match in matches)
        {
            match.Participants = await sql.QueryParticipantsAsync(
                "app.sql",
                "match_player_cards",
                new Dictionary<string, object?>
                {
                    ["match_id"] = match.MatchId
                });

            match.IsCreator = currentUserId is not null && match.CreatedByUserId == currentUserId.Value;
            match.HasJoined = currentUserId is not null && match.MatchUsers.Any(mu => mu.UserId == currentUserId.Value);
        }

        var activeEditForm = editForm ?? new MatchFormModel();
        if (editId is not null && editForm is null)
        {
            var editMatch = matches.FirstOrDefault(m => m.MatchId == editId.Value);
            if (editMatch is not null)
            {
                activeEditForm = new MatchFormModel
                {
                    MatchTime = editMatch.MatchTime.ToLocalTime(),
                    CourtId = editMatch.CourtId,
                    MatchType = editMatch.MatchType,
                    Players = editMatch.Players,
                    Details = editMatch.Details
                };
            }
        }

        return new MatchesPageModel
        {
            ActiveType = type,
            Form = form,
            EditForm = activeEditForm,
            Matches = matches,
            Courts = new SelectList(
                await dbContext.Courts.OrderBy(c => c.CourtName).ToListAsync(),
                nameof(Court.CourtId),
                nameof(Court.CourtName),
                form.CourtId),
            EditCourts = new SelectList(
                await dbContext.Courts.OrderBy(c => c.CourtName).ToListAsync(),
                nameof(Court.CourtId),
                nameof(Court.CourtName),
                activeEditForm.CourtId),
            IsAuthenticated = User.Identity?.IsAuthenticated ?? false,
            EditingMatchId = editId
        };
    }


    private async Task<string?> SaveProfileImageAsync(IFormFile? file)
    {
        if (file is null || file.Length == 0)
        {
            return null;
        }

        var extension = Path.GetExtension(file.FileName);
        if (string.IsNullOrWhiteSpace(extension))
        {
            extension = ".png";
        }

        var fileName = $"{Guid.NewGuid():N}{extension}";
        var folder = Path.Combine(Directory.GetCurrentDirectory(), "wwwroot", "profile-images");
        Directory.CreateDirectory(folder);

        var path = Path.Combine(folder, fileName);
        await using var stream = System.IO.File.Create(path);
        await file.CopyToAsync(stream);

        return $"/profile-images/{fileName}";
    }

    private async Task<AuthUserSqlResult?> GetCurrentUserAsync()
    {
        var userId = GetCurrentUserId();
        if (userId is null)
        {
            return null;
        }

        return await sql.QueryUserAsync(
            "app.sql",
            "profile_get_user_by_id",
            new Dictionary<string, object?>
            {
                ["user_id"] = userId.Value
            });
    }

    private long? GetCurrentUserId()
    {
        var userIdValue = User.FindFirstValue(ClaimTypes.NameIdentifier);
        return long.TryParse(userIdValue, out var userId) ? userId : null;
    }

    private bool IsCurrentUserMatchCreator(Match match)
    {
        var userId = GetCurrentUserId();
        return userId is not null && match.CreatedByUserId == userId.Value;
    }

    private string BuildMatchesUrl(string? type, long? matchId = null, long? editId = null)
    {
        var url = Url.Action(nameof(Matches), new { type, editId }) ?? "/App/Matches";
        return matchId is null ? url : $"{url}#match-{matchId.Value}";
    }

    private async Task SignInUserAsync(long userId, string displayName, string email)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, userId.ToString()),
            new(ClaimTypes.Name, string.IsNullOrWhiteSpace(displayName) ? email : displayName),
            new(ClaimTypes.Email, email)
        };

        await HttpContext.SignInAsync(
            CookieAuthenticationDefaults.AuthenticationScheme,
            new ClaimsPrincipal(new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme)));
    }

    private async Task CleanupExpiredMatchesAsync()
    {
        var expirationCutoff = DateTime.UtcNow.AddHours(-3);
        var expiredMatches = await dbContext.Matches
            .Where(m => m.MatchTime <= expirationCutoff)
            .ToListAsync();

        if (expiredMatches.Count == 0)
        {
            return;
        }

        dbContext.Matches.RemoveRange(expiredMatches);
        await dbContext.SaveChangesAsync();
    }

    private static DateTime NormalizeMatchTimeToUtc(DateTime value)
    {
        if (value.Kind == DateTimeKind.Utc)
        {
            return value;
        }

        var localTime = value.Kind == DateTimeKind.Unspecified
            ? DateTime.SpecifyKind(value, DateTimeKind.Local)
            : value;

        return localTime.ToUniversalTime();
    }
}

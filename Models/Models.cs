using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace PicklePalace.Models;

public class Court
{
    public long CourtId { get; set; }
    public string CourtName { get; set; } = string.Empty;
    public string AddressLine1 { get; set; } = string.Empty;
    public string City { get; set; } = string.Empty;
    public string State { get; set; } = string.Empty;
    public string? PostalCode { get; set; }
    public string? GoogleMapsUrl { get; set; }
    public ICollection<Match> Matches { get; set; } = new List<Match>();

    [NotMapped]
    public string FullAddress => string.Join(", ", new[] { AddressLine1, City, State, PostalCode }
        .Where(value => !string.IsNullOrWhiteSpace(value)));
}

public class Match
{
    public long MatchId { get; set; }
    public DateTime MatchTime { get; set; }
    public long CourtId { get; set; }
    public long? CreatedByUserId { get; set; }
    public string MatchType { get; set; } = string.Empty;
    public string Players { get; set; } = string.Empty;
    public string? Details { get; set; }
    public Court? Court { get; set; }
    public ICollection<MatchUser> MatchUsers { get; set; } = new List<MatchUser>();

    [NotMapped]
    public IReadOnlyList<ParticipantCardModel> Participants { get; set; } = [];

    [NotMapped]
    public bool IsCreator { get; set; }

    [NotMapped]
    public bool HasJoined { get; set; }
}

public class MatchUser
{
    public long MatchId { get; set; }
    public long UserId { get; set; }
    public Match? Match { get; set; }
}

public class HomePageModel
{
    public int CourtCount { get; set; }
    public int MatchCount { get; set; }
    public int CasualMatchCount { get; set; }
    public int TournamentMatchCount { get; set; }
    public IReadOnlyList<Court> FeaturedCourts { get; set; } = [];
    public IReadOnlyList<Match> CasualMatches { get; set; } = [];
    public IReadOnlyList<Match> TournamentMatches { get; set; } = [];
}

public class MatchesPageModel
{
    public string? ActiveType { get; set; }
    public MatchFormModel Form { get; set; } = new();
    public MatchFormModel EditForm { get; set; } = new();
    public IReadOnlyList<Match> Matches { get; set; } = [];
    public SelectList Courts { get; set; } = new(Array.Empty<object>());
    public SelectList EditCourts { get; set; } = new(Array.Empty<object>());
    public bool IsAuthenticated { get; set; }
    public long? EditingMatchId { get; set; }
}

public class MatchFormModel
{
    [Display(Name = "Match time")]
    public DateTime MatchTime { get; set; } = DateTime.Now.AddDays(2).Date.AddHours(18);

    [Display(Name = "Court")]
    public long CourtId { get; set; }

    [Required, Display(Name = "Match type")]
    public string MatchType { get; set; } = "casual";

    [Required]
    public string Players { get; set; } = "doubles";

    public string? Details { get; set; }
}

public class AuthPageModel
{
    public bool IsSignUp { get; set; }

    [Display(Name = "First name")]
    public string FirstName { get; set; } = string.Empty;

    [Display(Name = "Last name")]
    public string? LastName { get; set; }

    [Required, EmailAddress]
    public string Email { get; set; } = string.Empty;

    [Required, DataType(DataType.Password)]
    public string Password { get; set; } = string.Empty;

    [Display(Name = "Profile image")]
    public IFormFile? ProfileImageUpload { get; set; }
}

public class ParticipantCardModel
{
    public string Name { get; set; } = string.Empty;
    public string? ProfileImage { get; set; }
    public string? Details { get; set; }
}

public class ProfilePageModel
{
    [Display(Name = "First name")]
    public string FirstName { get; set; } = string.Empty;

    [Display(Name = "Last name")]
    public string? LastName { get; set; }

    [Required, EmailAddress]
    public string Email { get; set; } = string.Empty;

    public string? CurrentProfileImage { get; set; }

    [Display(Name = "Change profile image")]
    public IFormFile? ProfileImageUpload { get; set; }
}

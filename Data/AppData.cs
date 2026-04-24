using System.Data;
using System.Data.Common;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using PicklePalace.Models;

namespace PicklePalace.Data;

public class ApplicationDbContext(DbContextOptions<ApplicationDbContext> options) : DbContext(options)
{
    public DbSet<Court> Courts => Set<Court>();
    public DbSet<Match> Matches => Set<Match>();
    public DbSet<MatchUser> MatchUsers => Set<MatchUser>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        builder.Entity<Court>(entity =>
        {
            entity.ToTable("courts");
            entity.HasKey(c => c.CourtId);
            entity.Property(c => c.CourtId).HasColumnName("court_id");
            entity.Property(c => c.CourtName).HasColumnName("court_name");
            entity.Property(c => c.AddressLine1).HasColumnName("address_line_1");
            entity.Property(c => c.City).HasColumnName("city");
            entity.Property(c => c.State).HasColumnName("state");
            entity.Property(c => c.PostalCode).HasColumnName("postal_code");
            entity.Property(c => c.GoogleMapsUrl).HasColumnName("google_maps_url");
        });

        builder.Entity<Match>(entity =>
        {
            entity.ToTable("matches");
            entity.HasKey(m => m.MatchId);
            entity.Property(m => m.MatchId).HasColumnName("match_id");
            entity.Property(m => m.MatchTime).HasColumnName("match_time");
            entity.Property(m => m.CourtId).HasColumnName("court_id");
            entity.Property(m => m.CreatedByUserId).HasColumnName("created_by_user_id");
            entity.Property(m => m.MatchType).HasColumnName("match_type");
            entity.Property(m => m.Players).HasColumnName("players");
            entity.Property(m => m.Details).HasColumnName("details");

            entity.HasOne(m => m.Court)
                .WithMany(c => c.Matches)
                .HasForeignKey(m => m.CourtId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<MatchUser>(entity =>
        {
            entity.ToTable("match_users");
            entity.HasKey(mu => new { mu.MatchId, mu.UserId });
            entity.Property(mu => mu.MatchId).HasColumnName("match_id");
            entity.Property(mu => mu.UserId).HasColumnName("user_id");

            entity.HasOne(mu => mu.Match)
                .WithMany(m => m.MatchUsers)
                .HasForeignKey(mu => mu.MatchId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }
}

public class SqlFileQueryService(ApplicationDbContext dbContext, IWebHostEnvironment environment)
{
    public async Task<long> ExecuteScalarLongAsync(string fileName, string queryName, IDictionary<string, object?> parameters)
    {
        await using var command = await CreateCommandAsync(fileName, queryName, parameters);
        var value = await command.ExecuteScalarAsync();
        return value is null || value == DBNull.Value
            ? 0
            : Convert.ToInt64(value, CultureInfo.InvariantCulture);
    }

    public async Task<int> ExecuteNonQueryAsync(string fileName, string queryName, IDictionary<string, object?> parameters)
    {
        await using var command = await CreateCommandAsync(fileName, queryName, parameters);
        return await command.ExecuteNonQueryAsync();
    }

    public async Task<List<string>> QueryStringsAsync(string fileName, string queryName, IDictionary<string, object?> parameters)
    {
        await using var command = await CreateCommandAsync(fileName, queryName, parameters);
        await using var reader = await command.ExecuteReaderAsync();
        var values = new List<string>();

        while (await reader.ReadAsync())
        {
            if (!reader.IsDBNull(0))
            {
                values.Add(reader.GetString(0));
            }
        }

        return values;
    }

    public async Task<List<ParticipantCardModel>> QueryParticipantsAsync(string fileName, string queryName, IDictionary<string, object?> parameters)
    {
        await using var command = await CreateCommandAsync(fileName, queryName, parameters);
        await using var reader = await command.ExecuteReaderAsync();
        var values = new List<ParticipantCardModel>();

        while (await reader.ReadAsync())
        {
            var name = reader.IsDBNull(0) ? null : reader.GetString(0);
            values.Add(new ParticipantCardModel
            {
                Name = string.IsNullOrWhiteSpace(name) ? "Player" : name,
                ProfileImage = reader.IsDBNull(1) ? null : reader.GetString(1)
            });
        }

        return values;
    }

    public async Task<AuthUserSqlResult?> QueryUserAsync(string fileName, string queryName, IDictionary<string, object?> parameters)
    {
        await using var command = await CreateCommandAsync(fileName, queryName, parameters);
        await using var reader = await command.ExecuteReaderAsync(CommandBehavior.SingleRow);

        if (!await reader.ReadAsync())
        {
            return null;
        }

        return new AuthUserSqlResult
        {
            Id = reader.GetInt64(reader.GetOrdinal("id")),
            FirstName = GetNullableString(reader, "first_name"),
            LastName = GetNullableString(reader, "last_name"),
            Email = GetRequiredString(reader, "email"),
            PasswordHash = GetRequiredString(reader, "password_hash"),
            ProfileImage = GetNullableString(reader, "profile_image")
        };
    }

    private async Task<DbCommand> CreateCommandAsync(string fileName, string queryName, IDictionary<string, object?> parameters)
    {
        var connection = dbContext.Database.GetDbConnection();
        if (connection.State != ConnectionState.Open)
        {
            await connection.OpenAsync();
        }

        var command = connection.CreateCommand();
        command.CommandText = GetNamedQuery(fileName, queryName);

        foreach (var (key, value) in parameters)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = key.StartsWith('@') ? key : $"@{key}";
            parameter.Value = value ?? DBNull.Value;
            command.Parameters.Add(parameter);
        }

        return command;
    }

    private string GetNamedQuery(string fileName, string queryName)
    {
        var path = Path.Combine(environment.ContentRootPath, "db", fileName);
        var contents = File.ReadAllText(path);
        var marker = $"-- name: {queryName}";
        var start = contents.IndexOf(marker, StringComparison.OrdinalIgnoreCase);

        if (start < 0)
        {
            throw new InvalidOperationException($"Query '{queryName}' was not found in '{fileName}'.");
        }

        start += marker.Length;
        var end = contents.IndexOf("-- name:", start, StringComparison.OrdinalIgnoreCase);
        var block = end >= 0 ? contents[start..end] : contents[start..];
        var query = string.Join(Environment.NewLine,
            block.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                .Where(line => !line.TrimStart().StartsWith("--", StringComparison.Ordinal)))
            .Trim();

        if (string.IsNullOrWhiteSpace(query))
        {
            throw new InvalidOperationException($"Query '{queryName}' in '{fileName}' is empty.");
        }

        return query;
    }

    private static string? GetNullableString(DbDataReader reader, string columnName)
    {
        var ordinal = reader.GetOrdinal(columnName);
        return reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
    }

    private static string GetRequiredString(DbDataReader reader, string columnName) =>
        GetNullableString(reader, columnName)
        ?? throw new InvalidOperationException($"Column '{columnName}' must be returned by the SQL query.");
}

public sealed class AuthUserSqlResult
{
    public long Id { get; init; }
    public string? FirstName { get; init; }
    public string? LastName { get; init; }
    public string Email { get; init; } = string.Empty;
    public string PasswordHash { get; init; } = string.Empty;
    public string? ProfileImage { get; init; }
}

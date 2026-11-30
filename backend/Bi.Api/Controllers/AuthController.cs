using System.IdentityModel.Tokens.Jwt;
using System.Text.Json;
using System.Security.Claims;
using System.Text;
using Bi.Api.Models;
using Bi.Domain.Entities;
using Bi.Infrastructure.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;

namespace Bi.Api.Controllers;

/// <summary>
/// 认证控制器
/// </summary>
[ApiController]
[Route("api/v1/[controller]")]
public class AuthController : ControllerBase
{
    private readonly BiDbContext _db;
    private readonly IConfiguration _config;

    public AuthController(BiDbContext db, IConfiguration config)
    {
        _db = db;
        _config = config;
    }

    /// <summary>
    /// 用户登录
    /// </summary>
    [HttpPost("login")]
    public async Task<ActionResult<ApiResponse<LoginResponse>>> Login([FromBody] LoginRequest request)
    {
        var user = await _db.SysUsers
            .Include(u => u.UserRoles).ThenInclude(ur => ur.Role)
            .FirstOrDefaultAsync(u => u.Username == request.Username && u.IsEnabled);

        if (user == null)
            return Ok(ApiResponse<LoginResponse>.Fail("用户名或密码错误"));

        if (!PasswordHasher.Verify(request.Password, user.PasswordHash))
            return Ok(ApiResponse<LoginResponse>.Fail("用户名或密码错误"));

        // 旧格式（无盐 SHA256）登录时自动升级为 PBKDF2
        if (PasswordHasher.NeedsRehash(user.PasswordHash))
        {
            user.PasswordHash = PasswordHasher.Hash(request.Password);
            user.UpdatedAt = DateTime.UtcNow;
        }

        user.LastLoginAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();

        var roles = user.UserRoles
            .Where(ur => ur.Role != null && ur.Role.IsEnabled)
            .Select(ur => ur.Role!)
            .ToList();

        var token = GenerateJwtToken(user, roles);
        var permissions = roles
            .Where(r => !string.IsNullOrEmpty(r.Permissions))
            .SelectMany(r => JsonSerializer.Deserialize<List<string>>(r.Permissions!) ?? new List<string>())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        return Ok(ApiResponse<LoginResponse>.Success(new LoginResponse
        {
            Token = token,
            UserId = user.Id,
            Username = user.Username,
            RealName = user.RealName,
            Avatar = user.Avatar,
            Roles = roles.Select(r => r.RoleCode).ToList(),
            Permissions = permissions,
            OrgId = user.OrgId
        }));
    }

    /// <summary>
    /// 获取当前用户信息
    /// </summary>
    [HttpGet("userinfo")]
    [Authorize]
    public async Task<ActionResult<ApiResponse<UserInfoResponse>>> GetUserInfo()
    {
        var userIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (string.IsNullOrEmpty(userIdClaim) || !long.TryParse(userIdClaim, out var userId))
            return Ok(ApiResponse<UserInfoResponse>.Fail("无效的用户信息", 401));

        var user = await _db.SysUsers
            .Include(u => u.UserRoles).ThenInclude(ur => ur.Role)
            .FirstOrDefaultAsync(u => u.Id == userId);
        if (user == null || !user.IsEnabled)
            return Ok(ApiResponse<UserInfoResponse>.Fail("用户不存在或已禁用", 401));

        var roles = user.UserRoles
            .Where(ur => ur.Role != null && ur.Role.IsEnabled)
            .Select(ur => ur.Role!)
            .ToList();
        var permissions = roles
            .Where(r => !string.IsNullOrEmpty(r.Permissions))
            .SelectMany(r => JsonSerializer.Deserialize<List<string>>(r.Permissions!) ?? new List<string>())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        return Ok(ApiResponse<UserInfoResponse>.Success(new UserInfoResponse
        {
            UserId = user.Id,
            Username = user.Username,
            RealName = user.RealName,
            Email = user.Email,
            Phone = user.Phone,
            Avatar = user.Avatar,
            Roles = roles.Select(r => r.RoleCode).ToList(),
            Permissions = permissions,
            OrgId = user.OrgId
        }));
    }

    /// <summary>
    /// 用户自行修改密码（需旧密码）
    /// </summary>
    [HttpPost("change-password")]
    [Authorize]
    public async Task<ActionResult<ApiResponse<bool>>> ChangePassword([FromBody] ChangePasswordRequest request)
    {
        var userIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (!long.TryParse(userIdClaim, out var userId))
            return Ok(ApiResponse<bool>.Fail("无效的用户信息", 401));

        if (string.IsNullOrWhiteSpace(request.NewPassword) || request.NewPassword.Length < 6)
            return Ok(ApiResponse<bool>.Fail("新密码长度不能少于6位"));

        var user = await _db.SysUsers.FindAsync(userId);
        if (user == null || !user.IsEnabled)
            return Ok(ApiResponse<bool>.Fail("用户不存在或已禁用"));

        if (!PasswordHasher.Verify(request.OldPassword ?? "", user.PasswordHash))
            return Ok(ApiResponse<bool>.Fail("旧密码错误"));

        user.PasswordHash = PasswordHasher.Hash(request.NewPassword);
        user.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return Ok(ApiResponse<bool>.Success(true, "密码修改成功"));
    }

    private string GenerateJwtToken(SysUser user, List<SysRole> roles)
    {
        var jwtSection = _config.GetSection("Jwt");
        var secret = jwtSection["Secret"] ?? throw new InvalidOperationException("Jwt:Secret 未配置，拒绝签发 Token。请在 appsettings.json 中配置！");
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secret));
        var creds = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);
        var expires = DateTime.UtcNow.AddMinutes(double.Parse(jwtSection["ExpireMinutes"] ?? "1440"));
        var issuer = jwtSection["Issuer"] ?? "BiPlatform";
        var audience = jwtSection["Audience"] ?? "BiPlatformUsers";

        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new(ClaimTypes.Name, user.Username),
            new("realName", user.RealName ?? ""),
            new("orgId", user.OrgId?.ToString() ?? "")
        };
        foreach (var role in roles)
            claims.Add(new Claim(ClaimTypes.Role, role.RoleCode));

        var token = new JwtSecurityToken(
            issuer: issuer,
            audience: audience,
            claims: claims,
            expires: expires,
            signingCredentials: creds);

        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}

public class LoginRequest
{
    public string Username { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
}

public class LoginResponse
{
    public string Token { get; set; } = string.Empty;
    public long UserId { get; set; }
    public string Username { get; set; } = string.Empty;
    public string? RealName { get; set; }
    public string? Avatar { get; set; }
    public List<string> Roles { get; set; } = new();
    public List<string> Permissions { get; set; } = new();
    public long? OrgId { get; set; }
}

public class UserInfoResponse
{
    public long UserId { get; set; }
    public string Username { get; set; } = string.Empty;
    public string? RealName { get; set; }
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public string? Avatar { get; set; }
    public List<string> Roles { get; set; } = new();
    public List<string> Permissions { get; set; } = new();
    public long? OrgId { get; set; }
}

public class ChangePasswordRequest
{
    public string? OldPassword { get; set; }
    public string NewPassword { get; set; } = string.Empty;
}

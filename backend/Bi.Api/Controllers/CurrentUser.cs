using System.Security.Claims;

namespace Bi.Api.Controllers;

/// <summary>
/// 从当前请求中取登录用户信息（JWT 中的 NameIdentifier 声明）
/// </summary>
public static class CurrentUser
{
    public static long? Id(HttpContext http)
    {
        var claim = http.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        return long.TryParse(claim, out var id) ? id : null;
    }
}

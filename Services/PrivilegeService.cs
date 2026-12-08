using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using SACCOBlockChainSystem.Data;

namespace SACCOBlockChainSystem.Services
{
    public interface IPrivilegeService
    {
        Task<bool> UserHasPrivilegeAsync(ClaimsPrincipal user, string privilegeName);
        Task<HashSet<string>> GetUserPrivilegesAsync(ClaimsPrincipal user);
        Task<bool> IsSuperAdminAsync(ClaimsPrincipal user);
        void InvalidateCache(string userId);
    }
    public class PrivilegeService : IPrivilegeService
    {
        private readonly ApplicationDbContext _db;
        private readonly IMemoryCache _cache;
        private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(5);

        public PrivilegeService(ApplicationDbContext db, IMemoryCache cache)
        {
            _db = db;
            _cache = cache;
        }

        // ============================================================
        // Super Admin shortcut — bypasses all checks
        // ============================================================
        public Task<bool> IsSuperAdminAsync(ClaimsPrincipal user)
        {
            var role = user.FindFirstValue(ClaimTypes.Role);
            var group = user.FindFirstValue("UserGroup");

            var isSuper =
                role == "Super Admin" || group == "Super Admin" ||
                role == "SuperAdmin" || group == "SuperAdmin";

            return Task.FromResult(isSuper);
        }

        // ============================================================
        // Single privilege lookup
        // ============================================================
        public async Task<bool> UserHasPrivilegeAsync(ClaimsPrincipal user, string privilegeName)
        {
            if (user?.Identity?.IsAuthenticated != true) return false;

            if (await IsSuperAdminAsync(user)) return true;

            var set = await GetUserPrivilegesAsync(user);
            return set.Contains(privilegeName);
        }

        // ============================================================
        // Full privilege set for a user
        // ============================================================
        public async Task<HashSet<string>> GetUserPrivilegesAsync(ClaimsPrincipal user)
        {
            if (user?.Identity?.IsAuthenticated != true)
                return new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // Super Admin — return "everything" sentinel; a single lookup will short-circuit anyway
            if (await IsSuperAdminAsync(user))
                return new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "*" };

            var userId = user.FindFirstValue(ClaimTypes.NameIdentifier) ?? "anon";

            // The role text — either UserGroup claim or the Role claim
            var roleName = user.FindFirstValue("UserGroup")
                        ?? user.FindFirstValue(ClaimTypes.Role)
                        ?? "";

            if (string.IsNullOrWhiteSpace(roleName))
                return new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var cacheKey = $"priv:{userId}:{roleName}";

            var result = await _cache.GetOrCreateAsync(cacheKey, async entry =>
            {
                entry.AbsoluteExpirationRelativeToNow = CacheTtl;

                // 1. Resolve UserRoles.Id from RoleName
                var roleIds = await _db.UserRoles
                    .AsNoTracking()
                    .Where(r => r.RoleName == roleName && r.IsActive)
                    .Select(r => r.Id)
                    .ToListAsync();

                if (roleIds.Count == 0)
                    return new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                // 2. Load all privilege names mapped to that role
                var names = await _db.RolePrivileges
                    .AsNoTracking()
                    .Where(rp => roleIds.Contains(rp.RoleId))
                    .Join(_db.Privilages,
                          rp => rp.PrivilageId,
                          p => p.PrivilageId,
                          (rp, p) => p.Name)
                    .Where(name => name != null)
                    .Distinct()
                    .ToListAsync();

                return new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
            });

            return result ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        // ============================================================
        // Cache invalidation
        // ============================================================
        public void InvalidateCache(string userId)
        {
            // IMemoryCache has no enumeration; keep a sentinel key per user
            // OR simply wait for TTL. For simplicity we just no-op and rely on 5-min TTL.
            // If you want real invalidation, store a version token per user.
        }
    }
}
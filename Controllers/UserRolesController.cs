using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SACCOBlockChainSystem.Data;
using SACCOBlockChainSystem.Models;
using System.Security.Claims;
using System.Text;

namespace SACCOBlockChainSystem.Controllers
{
    [Authorize]
    public class UserRolesController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly ILogger<UserRolesController> _logger;

        public UserRolesController(ApplicationDbContext context, ILogger<UserRolesController> logger)
        {
            _context = context;
            _logger = logger;
        }

        // ============================================================
        // Access helpers
        // ============================================================
        // Anyone logged in can VIEW the page (read-only)
        private bool CanView()
        {
            var role = User.FindFirstValue(ClaimTypes.Role);
            var group = User.FindFirstValue("UserGroup");

            return role == "Super Admin"
                || group == "Super Admin"
                || role == "System Administrator"
                || group == "System Administrator"
                || role == "System Admin"
                || group == "System Admin";
        }

        // ✅ ONLY Super Admin can modify
        private bool IsSuperAdmin()
        {
            var role = User.FindFirstValue(ClaimTypes.Role);
            var group = User.FindFirstValue("UserGroup");

            return role == "Super Admin" || group == "Super Admin" || role == "System Administrator"
                || group == "System Administrator";
        }

        // ============================================================
        // GET: /UserRoles
        // ============================================================
        [HttpGet]
        public async Task<IActionResult> Index()
        {
            if (!CanView())
            {
                TempData["ErrorMessage"] = "Access denied. You do not have permission to view user roles.";
                return RedirectToAction("Index", "Home");
            }

            // Faster: project only the columns the view needs
            var roles = await _context.UserRoles
                .AsNoTracking()
                .OrderBy(r => r.DisplayOrder)
                .ThenBy(r => r.RoleName)
                .Select(r => new UserRole
                {
                    Id = r.Id,
                    RoleName = r.RoleName,
                    Description = r.Description,
                    IsActive = r.IsActive,
                    DisplayOrder = r.DisplayOrder,
                    CreatedAt = r.CreatedAt,
                    UpdatedAt = r.UpdatedAt
                })
                .ToListAsync();

            ViewBag.CanModify = IsSuperAdmin();
            return View(roles);
        }

        // ============================================================
        // POST: /UserRoles/Create  — Super Admin only
        // ============================================================
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create([FromBody] UserRole model)
        {
            if (!IsSuperAdmin())
                return Json(new { success = false, message = "Access denied. Only Super Administrators can create roles." });

            try
            {
                if (string.IsNullOrWhiteSpace(model.RoleName))
                    return Json(new { success = false, message = "Role name is required." });

                var name = model.RoleName.Trim();

                // ✅ Block any Super Admin / System Admin variant
                if (IsReservedRoleName(name))
                    return Json(new
                    {
                        success = false,
                        message = $"The role name '{name}' is reserved and cannot be created."
                    });

                var exists = await _context.UserRoles
                    .AnyAsync(r => r.RoleName.ToLower() == name.ToLower());

                if (exists)
                    return Json(new { success = false, message = $"Role '{name}' already exists." });

                var role = new UserRole
                {
                    RoleName = name,
                    Description = model.Description?.Trim(),
                    IsActive = model.IsActive,
                    DisplayOrder = model.DisplayOrder,
                    CreatedAt = DateTime.Now
                };

                _context.UserRoles.Add(role);
                await _context.SaveChangesAsync();

                _logger.LogInformation($"Role '{role.RoleName}' created by {User.Identity?.Name}");
                return Json(new
                {
                    success = true,
                    message = $"Role '{role.RoleName}' created successfully.",
                    role = new
                    {
                        id = role.Id,
                        roleName = role.RoleName,
                        description = role.Description,
                        isActive = role.IsActive,
                        displayOrder = role.DisplayOrder,
                        createdAt = role.CreatedAt.ToString("yyyy-MM-dd HH:mm"),
                        updatedAt = ""
                    }
                });
            }
            catch (DbUpdateException dbEx)
            {
                _logger.LogError(dbEx, "DB error creating role");
                return Json(new { success = false, message = "Database error. Please try again." });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error creating role");
                return Json(new { success = false, message = "An unexpected error occurred." });
            }
        }

        // ============================================================
        // POST: /UserRoles/Update — Super Admin only
        // ============================================================
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Update([FromBody] UserRole model)
        {
            if (!IsSuperAdmin())
                return Json(new { success = false, message = "Access denied. Only Super Administrators can update roles." });

            try
            {
                if (model.Id <= 0)
                    return Json(new { success = false, message = "Invalid role ID." });

                if (string.IsNullOrWhiteSpace(model.RoleName))
                    return Json(new { success = false, message = "Role name is required." });

                // ✅ Block renaming to a Super Admin / System Admin variant
                if (IsReservedRoleName(model.RoleName))
                    return Json(new
                    {
                        success = false,
                        message = $"The role name '{model.RoleName}' is reserved and cannot be used."
                    });

                var role = await _context.UserRoles.FirstOrDefaultAsync(r => r.Id == model.Id);
                if (role == null)
                    return Json(new { success = false, message = "Role not found." });

                var name = model.RoleName.Trim();

                var duplicate = await _context.UserRoles
                    .AnyAsync(r => r.Id != model.Id && r.RoleName.ToLower() == name.ToLower());

                if (duplicate)
                    return Json(new { success = false, message = $"Another role with name '{name}' already exists." });

                role.RoleName = name;
                role.Description = model.Description?.Trim();
                role.IsActive = model.IsActive;
                role.DisplayOrder = model.DisplayOrder;
                role.UpdatedAt = DateTime.Now;

                await _context.SaveChangesAsync();

                _logger.LogInformation($"Role '{role.RoleName}' (ID {role.Id}) updated by {User.Identity?.Name}");
                return Json(new
                {
                    success = true,
                    message = $"Role '{role.RoleName}' updated successfully.",
                    role = new
                    {
                        id = role.Id,
                        roleName = role.RoleName,
                        description = role.Description,
                        isActive = role.IsActive,
                        displayOrder = role.DisplayOrder,
                        createdAt = role.CreatedAt.ToString("yyyy-MM-dd HH:mm"),
                        updatedAt = role.UpdatedAt?.ToString("yyyy-MM-dd HH:mm") ?? ""
                    }
                });
            }
            catch (DbUpdateException dbEx)
            {
                _logger.LogError(dbEx, "DB error updating role");
                return Json(new { success = false, message = "Database error. Please try again." });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error updating role");
                return Json(new { success = false, message = "An unexpected error occurred." });
            }
        }

        // ============================================================
        // DELETE: /UserRoles/Delete/5 — Super Admin only
        // ============================================================
        [HttpDelete]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Delete(int id)
        {
            if (!IsSuperAdmin())
                return Json(new { success = false, message = "Access denied. Only Super Administrators can delete roles." });

            try
            {
                var role = await _context.UserRoles.FirstOrDefaultAsync(r => r.Id == id);
                if (role == null)
                    return Json(new { success = false, message = "Role not found." });

                _context.UserRoles.Remove(role);
                await _context.SaveChangesAsync();

                _logger.LogInformation($"Role '{role.RoleName}' (ID {role.Id}) deleted by {User.Identity?.Name}");
                return Json(new { success = true, message = $"Role '{role.RoleName}' deleted successfully." });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error deleting role {id}");
                return Json(new { success = false, message = "An error occurred while deleting the role." });
            }
        }

        // ============================================================
        // Reserved / protected role names that can never be created or renamed
        // ============================================================
        private static readonly HashSet<string> ReservedRoleNames = new(StringComparer.OrdinalIgnoreCase)
{
    "Super Admin",
    "SuperAdmin",
    "Super Admin ",
    "System Admin",
    "System Administrator",
    "SysAdmin",
    "Sys Admin"
};

        /// <summary>
        /// Normalizes a role name for comparison: removes spaces, hyphens,
        /// underscores, dots, and lowercases everything.
        /// e.g. "Super Admin", "super_admin", "Super-Admin", "superAdmin" → "superadmin"
        /// </summary>
        private static string NormalizeRoleName(string input)
        {
            if (string.IsNullOrWhiteSpace(input)) return string.Empty;

            var sb = new StringBuilder(input.Length);
            foreach (var ch in input)
            {
                if (char.IsLetterOrDigit(ch))
                    sb.Append(char.ToLowerInvariant(ch));
            }
            return sb.ToString();
        }

        /// <summary>
        /// Returns true if the given role name is a reserved / protected name.
        /// </summary>
        private static bool IsReservedRoleName(string roleName)
        {
            if (string.IsNullOrWhiteSpace(roleName)) return false;

            var normalized = NormalizeRoleName(roleName);

            // Exact-match against known reserved variants (already normalized)
            foreach (var reserved in ReservedRoleNames)
            {
                if (NormalizeRoleName(reserved) == normalized)
                    return true;
            }

            // Fuzzy catch: any variant containing "superadmin"
            if (normalized.Contains("superadmin"))
                return true;

            return false;
        }
    }
}
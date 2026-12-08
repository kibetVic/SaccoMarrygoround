using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SACCOBlockChainSystem.Data;
using SACCOBlockChainSystem.Models;
using System.Security.Claims;

namespace SACCOBlockChainSystem.Controllers
{
    [Authorize]
    public class RolePrivilegesController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly ILogger<RolePrivilegesController> _logger;

        public RolePrivilegesController(ApplicationDbContext context,
                                        ILogger<RolePrivilegesController> logger)
        {
            _context = context;
            _logger = logger;
        }

        // ============================================================
        // Access helpers
        // ============================================================
        private bool CanView()
        {
            var role = User.FindFirstValue(ClaimTypes.Role);
            var group = User.FindFirstValue("UserGroup");

            return role == "Super Admin" || group == "Super Admin";
        }

        private bool IsSuperAdmin()
        {
            var role = User.FindFirstValue(ClaimTypes.Role);
            var group = User.FindFirstValue("UserGroup");

            return role == "Super Admin" || group == "Super Admin";
        }

        // ============================================================
        // GET: /RolePrivileges?roleId=5
        // ------------------------------------------------------------
        // Loads:
        //   - all roles  (for the top selector)
        //   - all privileges grouped by Module
        //   - the set of privilege ids that the selected role already has
        // ============================================================
        [HttpGet]
        public async Task<IActionResult> Index(int? roleId = null)
        {
            if (!CanView())
            {
                TempData["ErrorMessage"] = "Access denied.";
                return RedirectToAction("Index", "Home");
            }

            // ---- 1. Roles list (ordered by DisplayOrder then name)
            var roles = await _context.UserRoles
                .AsNoTracking()
                .Where(r => r.IsActive)
                .OrderBy(r => r.DisplayOrder).ThenBy(r => r.RoleName)
                .Select(r => new { r.Id, r.RoleName })
                .ToListAsync();

            if (!roleId.HasValue && roles.Any())
                roleId = roles.First().Id;

            // ---- 2. All privileges, grouped by Module
            var allPrivileges = await _context.Privilages
                .AsNoTracking()
                .Where(p => p.IsActive)
                .OrderBy(p => p.Module).ThenBy(p => p.Name)
                .ToListAsync();

            var grouped = allPrivileges
                .GroupBy(p => string.IsNullOrWhiteSpace(p.Module) ? "Other" : p.Module!)
                .OrderBy(g => g.Key)
                .Select(g => new PrivilegeGroup
                {
                    Module = g.Key,
                    Items = g.OrderBy(p => p.Name).ToList()
                })
                .ToList();

            // ---- 3. Existing mappings for the selected role (GLOBAL — no company filter)
            var selectedPrivilegeIds = new HashSet<int>();
            if (roleId.HasValue)
            {
                selectedPrivilegeIds = (await _context.RolePrivileges
                    .AsNoTracking()
                    .Where(rp => rp.RoleId == roleId.Value)
                    .Select(rp => rp.PrivilageId)
                    .ToListAsync())
                    .ToHashSet();
            }

            // ---- 4. Pass to the view
            ViewBag.Roles = roles;
            ViewBag.SelectedRoleId = roleId;
            ViewBag.CanModify = IsSuperAdmin();
            ViewBag.SelectedPrivilegeIds = selectedPrivilegeIds;

            return View(grouped);
        }

        // ============================================================
        // POST: /RolePrivileges/Save
        // ------------------------------------------------------------
        // Body:
        //   roleId           : int
        //   privilegeIds     : int[]  (the ones currently checked)
        // ------------------------------------------------------------
        // Reconciles (GLOBAL — no company):
        //   - rows in DB but not in privilegeIds  → DELETE
        //   - rows in privilegeIds but not in DB  → INSERT
        // ============================================================
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Save([FromBody] SaveRolePrivilegesInput input)
        {
            if (!IsSuperAdmin())
                return Json(new { success = false, message = "Only Super Admins can save role privileges." });

            if (input == null || input.RoleId <= 0)
                return Json(new { success = false, message = "Invalid role." });

            try
            {
                var role = await _context.UserRoles
                    .FirstOrDefaultAsync(r => r.Id == input.RoleId);
                if (role == null)
                    return Json(new { success = false, message = "Role not found." });

                // Sanitize incoming ids
                var incomingIds = (input.PrivilegeIds ?? new List<int>())
                    .Distinct()
                    .ToList();

                // Validate each privilege exists
                var validIds = await _context.Privilages
                    .Where(p => incomingIds.Contains(p.PrivilageId))
                    .Select(p => p.PrivilageId)
                    .ToListAsync();

                // ---- Load existing mappings for this role (GLOBAL)
                var existing = await _context.RolePrivileges
                    .Where(rp => rp.RoleId == input.RoleId)
                    .ToListAsync();

                var existingIds = existing.Select(e => e.PrivilageId).ToHashSet();

                // ---- Deletes (in DB but not incoming)
                var toDelete = existing
                    .Where(e => !validIds.Contains(e.PrivilageId))
                    .ToList();

                // ---- Inserts (incoming but not in DB)
                var toInsertIds = validIds
                    .Where(id => !existingIds.Contains(id))
                    .ToList();

                var toInsert = toInsertIds
                    .Select(pid => new RolePrivilege
                    {
                        RoleId = input.RoleId,
                        PrivilageId = pid,
                        CreatedBy = User.Identity?.Name,
                        DateCreated = DateTime.Now
                    })
                    .ToList();

                // ---- Apply
                if (toDelete.Any())
                    _context.RolePrivileges.RemoveRange(toDelete);

                if (toInsert.Any())
                    _context.RolePrivileges.AddRange(toInsert);

                await _context.SaveChangesAsync();

                _logger.LogInformation(
                    "RolePrivileges updated for RoleId={RoleId}: +{Added} -{Removed} by {User}",
                    input.RoleId, toInsert.Count, toDelete.Count, User.Identity?.Name);

                return Json(new
                {
                    success = true,
                    message = $"Saved. Added {toInsert.Count}, removed {toDelete.Count}.",
                    added = toInsert.Count,
                    removed = toDelete.Count
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error saving role privileges for RoleId={RoleId}", input?.RoleId);
                return Json(new { success = false, message = "Unexpected error saving privileges." });
            }
        }

        // ============================================================
        // GET: /RolePrivileges/GetRoleMappings?roleId=5
        // ------------------------------------------------------------
        // Optional AJAX helper: return the privilege ids for a role
        // ============================================================
        [HttpGet]
        public async Task<IActionResult> GetRoleMappings(int roleId)
        {
            if (!CanView())
                return Json(new { success = false, message = "Access denied." });

            var ids = await _context.RolePrivileges
                .AsNoTracking()
                .Where(rp => rp.RoleId == roleId)
                .Select(rp => rp.PrivilageId)
                .ToListAsync();

            return Json(new { success = true, privilegeIds = ids });
        }
    }

    // ============================================================
    // DTOs
    // ============================================================
    public class PrivilegeGroup
    {
        public string Module { get; set; } = "";
        public List<Privillage> Items { get; set; } = new();
    }

    public class SaveRolePrivilegesInput
    {
        public int RoleId { get; set; }
        public List<int>? PrivilegeIds { get; set; }
    }
}
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SACCOBlockChainSystem.Data;
using SACCOBlockChainSystem.Models;
using System.Security.Claims;

namespace SACCOBlockChainSystem.Controllers
{
    [Authorize]
    public class PrivillagesController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly ILogger<PrivillagesController> _logger;

        public PrivillagesController(ApplicationDbContext context,
                                     ILogger<PrivillagesController> logger)
        {
            _context = context;
            _logger = logger;
        }

        // ============================================================
        // Only Super Admins / System Admins can manage privileges
        // ============================================================
        private bool CanManage()
        {
            var role = User.FindFirstValue(ClaimTypes.Role);
            var group = User.FindFirstValue("UserGroup");

            return role == "Super Admin" || group == "Super Admin";
        }

        // ============================================================
        // GET: /Privillages           (list + optional filter)
        // ============================================================
        [HttpGet]
        public async Task<IActionResult> Index(string? module, string? search)
        {
            if (!CanManage())
            {
                TempData["ErrorMessage"] = "Access denied.";
                return RedirectToAction("Index", "Home");
            }

            var query = _context.Privilages.AsNoTracking().AsQueryable();

            if (!string.IsNullOrWhiteSpace(module))
                query = query.Where(p => p.Module == module);

            if (!string.IsNullOrWhiteSpace(search))
            {
                search = search.Trim();
                query = query.Where(p =>
                    p.Name.Contains(search) ||
                    p.Controller.Contains(search) ||
                    p.Action.Contains(search) ||
                    (p.Description != null && p.Description.Contains(search)));
            }

            var list = await query
                .OrderBy(p => p.Module)
                .ThenBy(p => p.Controller)
                .ThenBy(p => p.Action)
                .ToListAsync();

            ViewBag.Modules = await _context.Privilages
                                        .Where(p => p.Module != null)
                                        .Select(p => p.Module!)
                                        .Distinct()
                                        .OrderBy(m => m)
                                        .ToListAsync();
            ViewBag.SelectedModule = module;
            ViewBag.Search = search;
            ViewBag.Total = await _context.Privilages.CountAsync();
            ViewBag.CanManage = true;

            return View(list);
        }

        // ============================================================
        // GET: /Privillages/Create
        // ============================================================
        [HttpGet]
        public IActionResult Create()
        {
            if (!CanManage())
            {
                TempData["ErrorMessage"] = "Access denied.";
                return RedirectToAction("Index", "Home");
            }

            return View(new Privillage { IsActive = true });
        }

        // ============================================================
        // POST: /Privillages/Create
        // ============================================================
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create(Privillage model)
        {
            if (!CanManage())
                return Json(new { success = false, message = "Access denied." });

            // Auto-build the Name from Controller + Action
            model.Controller = (model.Controller ?? "").Trim();
            model.Action = (model.Action ?? "").Trim();
            model.Name = $"{model.Controller}.{model.Action}";

            // --- KEY FIX: we just rebuilt Name server-side; drop any ModelState
            //     error that came from the client omitting it.
            ModelState.Remove(nameof(model.Name));
            ModelState.Remove(nameof(model.Controller));
            ModelState.Remove(nameof(model.Action));

            // Uniqueness check
            bool exists = await _context.Privilages.AnyAsync(p => p.Name == model.Name);
            if (exists)
                ModelState.AddModelError(nameof(model.Name), $"Privilege '{model.Name}' already exists.");

            // Re-validate controller/action explicitly
            if (string.IsNullOrWhiteSpace(model.Controller))
                ModelState.AddModelError(nameof(model.Controller), "Controller is required.");
            if (string.IsNullOrWhiteSpace(model.Action))
                ModelState.AddModelError(nameof(model.Action), "Action is required.");

            if (!ModelState.IsValid)
            {
                var errors = ModelState.Values
                    .SelectMany(v => v.Errors)
                    .Select(e => e.ErrorMessage)
                    .ToList();
                return Json(new { success = false, message = string.Join(" | ", errors) });
            }

            model.CreatedBy = User.Identity?.Name;
            model.DateCreated = DateTime.Now;

            _context.Privilages.Add(model);
            await _context.SaveChangesAsync();

            _logger.LogInformation("Privilege {Name} created by {User}",
                model.Name, User.Identity?.Name);

            return Json(new
            {
                success = true,
                message = $"Privilege '{model.Name}' created.",
                id = model.PrivilageId,
                name = model.Name,
                controller = model.Controller,
                action = model.Action,
                module = model.Module,
                description = model.Description
            });
        }

        

        // ============================================================
        // GET: /Privillages/Edit/5
        // ============================================================
        [HttpGet]
        public async Task<IActionResult> Edit(int id)
        {
            if (!CanManage())
            {
                TempData["ErrorMessage"] = "Access denied.";
                return RedirectToAction("Index", "Home");
            }

            var priv = await _context.Privilages.FindAsync(id);
            if (priv == null)
            {
                TempData["ErrorMessage"] = "Privilege not found.";
                return RedirectToAction(nameof(Index));
            }

            return View(priv);
        }

        // ============================================================
        // POST: /Privillages/Edit/5
        // ============================================================
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Edit(int id, Privillage model)
        {
            if (!CanManage())
                return Json(new { success = false, message = "Access denied." });

            var priv = await _context.Privilages.FindAsync(id);
            if (priv == null)
                return Json(new { success = false, message = "Privilege not found." });

            model.Controller = (model.Controller ?? "").Trim();
            model.Action = (model.Action ?? "").Trim();
            model.Name = $"{model.Controller}.{model.Action}";

            bool duplicate = await _context.Privilages
                .AnyAsync(p => p.Name == model.Name && p.PrivilageId != id);

            if (duplicate)
                return Json(new { success = false, message = $"Privilege '{model.Name}' already exists." });

            priv.Name = model.Name;
            priv.Controller = model.Controller;
            priv.Action = model.Action;
            priv.Description = model.Description;
            priv.Module = model.Module;
            priv.IsActive = model.IsActive;
            priv.UpdatedBy = User.Identity?.Name;
            priv.DateUpdated = DateTime.Now;

            await _context.SaveChangesAsync();

            _logger.LogInformation("Privilege {Id} updated by {User}",
                id, User.Identity?.Name);

            return Json(new
            {
                success = true,
                message = "Privilege updated.",
                id = priv.PrivilageId,
                name = priv.Name,
                controller = priv.Controller,
                action = priv.Action,
                module = priv.Module,
                description = priv.Description,
                isActive = priv.IsActive
            });
        }

        // ============================================================
        // POST: /Privillages/Delete/5
        // ============================================================
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Delete(int id)
        {
            if (!CanManage())
                return Json(new { success = false, message = "Access denied." });

            var priv = await _context.Privilages.FindAsync(id);
            if (priv == null)
                return Json(new { success = false, message = "Privilege not found." });

            // (Optional safety) — block delete if mapped to any role
            // bool inUse = await _context.RolePrivileges.AnyAsync(rp => rp.PrivilageId == id);
            // if (inUse) return Json(new { success = false, message = "Privilege is in use by one or more roles." });

            _context.Privilages.Remove(priv);
            await _context.SaveChangesAsync();

            _logger.LogInformation("Privilege {Id} deleted by {User}",
                id, User.Identity?.Name);

            return Json(new { success = true, message = "Privilege deleted." });
        }

        // ============================================================
        // POST: /Privillages/ToggleActive/5
        // ============================================================
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ToggleActive(int id)
        {
            if (!CanManage())
                return Json(new { success = false, message = "Access denied." });

            var priv = await _context.Privilages.FindAsync(id);
            if (priv == null)
                return Json(new { success = false, message = "Privilege not found." });

            priv.IsActive = !priv.IsActive;
            priv.UpdatedBy = User.Identity?.Name;
            priv.DateUpdated = DateTime.Now;
            await _context.SaveChangesAsync();

            return Json(new
            {
                success = true,
                message = priv.IsActive ? "Privilege activated." : "Privilege deactivated.",
                isActive = priv.IsActive
            });
        }
    }
}
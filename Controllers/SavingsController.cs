using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SACCOBlockChainSystem.Data;
using SACCOBlockChainSystem.Models;
using SACCOBlockChainSystem.Services;

namespace SACCOBlockChainSystem.Controllers
{
    [Authorize]
    public class SavingsController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly ICompanyContextService _companyContextService;
        private readonly ILogger<SavingsController> _logger;

        public SavingsController(
            ApplicationDbContext context,
            ICompanyContextService companyContextService,
            ILogger<SavingsController> logger)
        {
            _context = context;
            _companyContextService = companyContextService;
            _logger = logger;
        }

        // ============================================================
        // COMPANY CODE RESOLUTION
        // ============================================================
        private string? GetUserCompanyCode()
        {
            try
            {
                var claim = User.FindFirst("CompanyCode")?.Value;
                if (!string.IsNullOrEmpty(claim)) return claim.Trim();

                var session = HttpContext.Session.GetString("CompanyCode");
                if (!string.IsNullOrEmpty(session)) return session;

                var ctx = _companyContextService.GetCurrentCompanyCode();
                if (!string.IsNullOrEmpty(ctx)) return ctx;

                return null;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error getting company code");
                return null;
            }
        }

        // ============================================================
        // DASHBOARD
        // ------------------------------------------------------------
        // Shows ONLY savings/capital contributions for the CURRENT
        // company, enriched with member name + share type name.
        // ============================================================
        public async Task<IActionResult> Index()
        {
            var companyCode = GetUserCompanyCode();

            if (string.IsNullOrEmpty(companyCode))
            {
                TempData["Error"] = "Unable to determine company code. Please log in again.";
                return View(new SavingsDashboardViewModel());
            }

            // --------------------------------------------------------
            // 1) Load the savings + capital rows for this company
            // --------------------------------------------------------
            var rawContribs = await _context.Contribs
                .Where(c => c.CompanyCode == companyCode
                         && c.Remarks != null
                         && (c.Remarks.ToLower() == "savings" ||
                             c.Remarks.ToLower() == "capital"))
                .OrderByDescending(c => c.ContrDate)
                .ToListAsync();

            // --------------------------------------------------------
            // 2) Load member and share type lookups (single query each)
            // --------------------------------------------------------
            var memberNos = rawContribs
                .Select(c => c.MemberNo)
                .Where(m => !string.IsNullOrEmpty(m))
                .Distinct()
                .ToList();

            var members = await _context.Members
                .Where(m => m.CompanyCode == companyCode && memberNos.Contains(m.MemberNo))
                .Select(m => new
                {
                    m.MemberNo,
                    m.Surname,
                    m.OtherNames,
                    m.Idno
                })
                .ToDictionaryAsync(m => m.MemberNo, m => m);

            var shareCodes = rawContribs
                .Select(c => c.Sharescode)
                .Where(s => !string.IsNullOrEmpty(s))
                .Distinct()
                .ToList();

            var shareTypes = await _context.Sharetypes
                .Where(s => s.CompanyCode == companyCode && shareCodes.Contains(s.SharesCode))
                .ToDictionaryAsync(s => s.SharesCode, s => s);

            // --------------------------------------------------------
            // 3) Build the view model rows
            // --------------------------------------------------------
            var rows = rawContribs.Select(c =>
            {
                members.TryGetValue(c.MemberNo ?? "", out var m);
                shareTypes.TryGetValue(c.Sharescode ?? "", out var st);

                var fullName = m != null
                    ? $"{m.Surname ?? ""} {m.OtherNames ?? ""}".Trim()
                    : "";

                return new SavingsRowViewModel
                {
                    Id = c.Id,
                    MemberNo = c.MemberNo ?? "",
                    MemberName = string.IsNullOrEmpty(fullName) ? (c.MemberNo ?? "N/A") : fullName,
                    IdNo = m?.Idno ?? "N/A",
                    SharesCode = c.Sharescode ?? "",
                    SharesType = st?.SharesType ?? c.Sharescode ?? "Unknown",
                    Remarks = c.Remarks ?? "",
                    Amount = c.Amount ?? 0,
                    ContrDate = c.ContrDate,
                    ReceiptNo = c.ReceiptNo,
                    TransactionNo = c.TransactionNo,
                    BlockchainTxId = c.BlockchainTxId,
                    IsVerified = !string.IsNullOrEmpty(c.BlockchainTxId),
                    TransBy = c.TransBy
                };
            }).ToList();

            // --------------------------------------------------------
            // 4) Group by share type for the summary
            // --------------------------------------------------------
            var byShareType = rows
                .GroupBy(r => new { r.SharesCode, r.SharesType })
                .Select(g => new SavingsByShareTypeViewModel
                {
                    SharesCode = g.Key.SharesCode,
                    SharesType = g.Key.SharesType,
                    TotalAmount = g.Sum(x => x.Amount),
                    Count = g.Count()
                })
                .OrderByDescending(g => g.TotalAmount)
                .ToList();

            // --------------------------------------------------------
            // 5) Assemble the final view model
            // --------------------------------------------------------
            var vm = new SavingsDashboardViewModel
            {
                CompanyCode = companyCode,
                Rows = rows,
                TotalSavings = rows
                    .Where(r => string.Equals(r.Remarks, "savings", StringComparison.OrdinalIgnoreCase))
                    .Sum(r => r.Amount),
                TotalCapital = rows
                    .Where(r => string.Equals(r.Remarks, "capital", StringComparison.OrdinalIgnoreCase))
                    .Sum(r => r.Amount),
                TotalAmount = rows.Sum(r => r.Amount),
                TotalRecords = rows.Count,
                VerifiedCount = rows.Count(r => r.IsVerified),
                PendingCount = rows.Count(r => !r.IsVerified),
                ByShareType = byShareType
            };

            return View(vm);
        }

        // ============================================================
        // MEMBER SAVINGS (kept for backwards compatibility)
        // ============================================================
        public async Task<IActionResult> GetMemberSavings(string memberNo)
        {
            var companyCode = GetUserCompanyCode();
            if (string.IsNullOrEmpty(companyCode) || string.IsNullOrEmpty(memberNo))
            {
                TempData["Error"] = "Member number is required.";
                return RedirectToAction(nameof(Index));
            }

            var data = await _context.Contribs
                .Where(x => x.MemberNo == memberNo
                         && x.CompanyCode == companyCode
                         && x.Remarks != null
                         && (x.Remarks.ToLower() == "savings" ||
                             x.Remarks.ToLower() == "capital"))
                .OrderByDescending(x => x.ContrDate)
                .ToListAsync();

            ViewBag.MemberNo = memberNo;
            ViewBag.TotalSavings = data.Sum(x => x.Amount ?? 0);
            ViewBag.CompanyCode = companyCode;

            return View(data);
        }
    }

    // ================================================================
    // VIEW MODELS
    // ================================================================
    public class SavingsDashboardViewModel
    {
        public string CompanyCode { get; set; } = "";
        public List<SavingsRowViewModel> Rows { get; set; } = new();
        public List<SavingsByShareTypeViewModel> ByShareType { get; set; } = new();

        public decimal TotalSavings { get; set; }
        public decimal TotalCapital { get; set; }
        public decimal TotalAmount { get; set; }

        public int TotalRecords { get; set; }
        public int VerifiedCount { get; set; }
        public int PendingCount { get; set; }
    }

    public class SavingsRowViewModel
    {
        public int Id { get; set; }
        public string MemberNo { get; set; } = "";
        public string MemberName { get; set; } = "";
        public string IdNo { get; set; } = "";
        public string SharesCode { get; set; } = "";
        public string SharesType { get; set; } = "";
        public string Remarks { get; set; } = "";
        public decimal Amount { get; set; }
        public DateTime? ContrDate { get; set; }
        public string? ReceiptNo { get; set; }
        public string? TransactionNo { get; set; }
        public string? BlockchainTxId { get; set; }
        public bool IsVerified { get; set; }
        public string? TransBy { get; set; }
    }

    public class SavingsByShareTypeViewModel
    {
        public string SharesCode { get; set; } = "";
        public string SharesType { get; set; } = "";
        public decimal TotalAmount { get; set; }
        public int Count { get; set; }
    }
}
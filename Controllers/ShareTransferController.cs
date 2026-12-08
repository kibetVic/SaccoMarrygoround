using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SACCOBlockChainSystem.Data;
using SACCOBlockChainSystem.Models;
using SACCOBlockChainSystem.Models.DTOs;
using SACCOBlockChainSystem.Services;

namespace SACCOBlockChainSystem.Controllers
{
    [Authorize]
    public class ShareTransferController : Controller
    {
        private readonly IShareTransferService _shareTransferService;
        private readonly ILogger<ShareTransferController> _logger;
        private readonly ApplicationDbContext _context;
        private readonly ICompanyContextService _companyContextService;

        public ShareTransferController(
            IShareTransferService shareTransferService,
            ILogger<ShareTransferController> logger,
            ApplicationDbContext context,
            ICompanyContextService companyContextService)
        {
            _shareTransferService = shareTransferService;
            _logger = logger;
            _context = context;
            _companyContextService = companyContextService;
        }

        private string GetUserCompanyCode()
        {
            var code = User.FindFirst("CompanyCode")?.Value
                    ?? HttpContext.Session.GetString("CompanyCode")
                    ?? _companyContextService.GetCurrentCompanyCode();

            if (string.IsNullOrWhiteSpace(code))
                throw new InvalidOperationException("Company code not found. Please log in again.");

            return code.Trim();
        }

        // ============================================================
        // INDEX
        // ============================================================
        [HttpGet]
        public async Task<IActionResult> Index(string status = "All")
        {
            try
            {
                var companyCode = GetUserCompanyCode();
                var query = _context.ShareTransfers
                    .Include(t => t.Transferor)
                    .Include(t => t.Transferee)
                    .Include(t => t.ShareType)
                    .Where(t => t.CompanyCode == companyCode);

                if (status != "All")
                    query = query.Where(t => t.Status == status);

                var rows = await query
                    .OrderByDescending(t => t.CreatedAt)
                    .ToListAsync();

                var dto = rows.Select(t => new ShareTransferResponseDTO
                {
                    Id = t.Id,
                    TransferNo = t.TransferNo,
                    TransferorMemberNo = t.TransferorMemberNo,
                    TransferorName = t.Transferor != null ? $"{t.Transferor.Surname} {t.Transferor.OtherNames}".Trim() : "",
                    TransfereeMemberNo = t.TransfereeMemberNo,
                    TransfereeName = t.Transferee != null ? $"{t.Transferee.Surname} {t.Transferee.OtherNames}".Trim() : "",
                    SharesCode = t.SharesCode,
                    SharesType = t.ShareType?.SharesType ?? t.SharesCode,
                    NumberOfShares = t.NumberOfShares,
                    PricePerShare = t.PricePerShare,
                    TotalAmount = t.TotalAmount,
                    TransferFee = t.TransferFee,
                    StampDuty = t.StampDuty,
                    OtherCharges = t.OtherCharges,
                    TotalCharges = t.TotalCharges,
                    TransferDate = t.TransferDate,
                    TransferType = t.TransferType,
                    Status = t.Status,
                    ApprovedBy = t.ApprovedBy,
                    ApprovalDate = t.ApprovalDate,
                    BlockchainTxId = t.BlockchainTxId,
                    CreatedAt = t.CreatedAt,
                    CreatedBy = t.CreatedBy
                }).ToList();

                ViewBag.CurrentStatus = status;
                return View(dto);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading share transfers");
                TempData["ErrorMessage"] = "Error loading share transfers";
                return View(new List<ShareTransferResponseDTO>());
            }
        }

        // ============================================================
        // CREATE (GET)
        // ============================================================
        [HttpGet]
        public async Task<IActionResult> Create()
        {
            var companyCode = GetUserCompanyCode();

            ViewBag.ShareTypes = await _context.Sharetypes
                .Where(s => s.CompanyCode == companyCode)
                .OrderBy(s => s.SharesType)
                .ToListAsync();

            return View(new ShareTransferDTO
            {
                TransferDate = DateTime.Now,
                TransferType = "Sale",
                PricePerShare = 100,
                TransferFee = 0,
                StampDuty = 0,
                OtherCharges = 0
            });
        }

        // ============================================================
        // CREATE (POST)
        // ============================================================
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create(ShareTransferDTO dto)
        {
            try
            {
                var companyCode = GetUserCompanyCode();

                if (!ModelState.IsValid)
                {
                    ViewBag.ShareTypes = await _context.Sharetypes
                        .Where(s => s.CompanyCode == companyCode).ToListAsync();
                    return View(dto);
                }

                var transfer = await _shareTransferService.CreateAsync(
                    dto, companyCode, User.Identity?.Name ?? "SYSTEM");

                TempData["SuccessMessage"] =
                    $"Share transfer {transfer.TransferNo} created and is now Pending approval.";
                return RedirectToAction("Details", new { id = transfer.Id });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error creating share transfer");
                ModelState.AddModelError("", ex.Message);
                ViewBag.ShareTypes = await _context.Sharetypes
                    .Where(s => s.CompanyCode == GetUserCompanyCode()).ToListAsync();
                return View(dto);
            }
        }

        // ============================================================
        // DETAILS
        // ============================================================
        [HttpGet]
        public async Task<IActionResult> Details(int id)
        {
            var companyCode = GetUserCompanyCode();
            var transfer = await _context.ShareTransfers
                .Include(t => t.Transferor)
                .Include(t => t.Transferee)
                .Include(t => t.ShareType)
                .Include(t => t.Approvals)
                .Include(t => t.Documents)
                .FirstOrDefaultAsync(t => t.Id == id && t.CompanyCode == companyCode);

            if (transfer == null)
            {
                TempData["ErrorMessage"] = "Share transfer not found";
                return RedirectToAction("Index");
            }
            return View(transfer);
        }

        // ============================================================
        // APPROVE (POST)
        // ============================================================
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Approve(int id, string? comments)
        {
            try
            {
                var companyCode = GetUserCompanyCode();
                await _shareTransferService.ApproveAsync(
                    id, companyCode, User.Identity?.Name ?? "SYSTEM", comments);
                TempData["SuccessMessage"] = "Transfer approved. Waiting for completion.";
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error approving transfer {Id}", id);
                TempData["ErrorMessage"] = ex.Message;
            }
            return RedirectToAction("Details", new { id });
        }

        // ============================================================
        // REJECT (POST)
        // ============================================================
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Reject(int id, string reason)
        {
            try
            {
                var companyCode = GetUserCompanyCode();
                await _shareTransferService.RejectAsync(
                    id, companyCode, User.Identity?.Name ?? "SYSTEM", reason);
                TempData["SuccessMessage"] = "Transfer rejected.";
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error rejecting transfer {Id}", id);
                TempData["ErrorMessage"] = ex.Message;
            }
            return RedirectToAction("Details", new { id });
        }

        // ============================================================
        // CANCEL (POST)
        // ============================================================
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Cancel(int id, string reason)
        {
            try
            {
                var companyCode = GetUserCompanyCode();
                await _shareTransferService.CancelAsync(
                    id, companyCode, User.Identity?.Name ?? "SYSTEM", reason);
                TempData["SuccessMessage"] = "Transfer cancelled.";
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error cancelling transfer {Id}", id);
                TempData["ErrorMessage"] = ex.Message;
            }
            return RedirectToAction("Details", new { id });
        }

        // ============================================================
        // COMPLETE (POST) — moves shares, updates 6 tables + GL + blockchain
        // ============================================================
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Complete(int id)
        {
            try
            {
                var companyCode = GetUserCompanyCode();
                var transfer = await _shareTransferService.CompleteAsync(
                    id, companyCode, User.Identity?.Name ?? "SYSTEM");
                TempData["SuccessMessage"] =
                    $"Transfer {transfer.TransferNo} completed. Shares moved, ledger + GL updated.";
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error completing transfer {Id}", id);
                TempData["ErrorMessage"] = ex.Message;
            }
            return RedirectToAction("Details", new { id });
        }

        // ============================================================
        // EDIT (GET) — only for Pending
        // ============================================================
        [HttpGet]
        public async Task<IActionResult> Edit(int id)
        {
            var companyCode = GetUserCompanyCode();
            var transfer = await _context.ShareTransfers
                .FirstOrDefaultAsync(t => t.Id == id && t.CompanyCode == companyCode);

            if (transfer == null) { TempData["ErrorMessage"] = "Not found"; return RedirectToAction("Index"); }
            if (transfer.Status != "Pending")
            {
                TempData["ErrorMessage"] = "Only Pending transfers can be edited.";
                return RedirectToAction("Details", new { id });
            }

            ViewBag.ShareTypes = await _context.Sharetypes
                .Where(s => s.CompanyCode == companyCode).ToListAsync();
            ViewBag.TransferNo = transfer.TransferNo;

            return View(new ShareTransferDTO
            {
                TransferNo = transfer.TransferNo,
                TransferorMemberNo = transfer.TransferorMemberNo,
                TransfereeMemberNo = transfer.TransfereeMemberNo,
                SharesCode = transfer.SharesCode,
                NumberOfShares = transfer.NumberOfShares,
                PricePerShare = transfer.PricePerShare,
                TransferDate = transfer.TransferDate,
                TransferType = transfer.TransferType,
                TransferFee = transfer.TransferFee,
                StampDuty = transfer.StampDuty,
                OtherCharges = transfer.OtherCharges,
                PaymentMethod = transfer.PaymentMethod,
                PaymentReference = transfer.PaymentReference,
                Remarks = transfer.Remarks
            });
        }

        // ============================================================
        // EDIT (POST)
        // ============================================================
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Edit(int id, ShareTransferDTO dto)
        {
            try
            {
                var companyCode = GetUserCompanyCode();
                var transfer = await _context.ShareTransfers
                    .FirstOrDefaultAsync(t => t.Id == id && t.CompanyCode == companyCode);

                if (transfer == null) { TempData["ErrorMessage"] = "Not found"; return RedirectToAction("Index"); }
                if (transfer.Status != "Pending")
                {
                    TempData["ErrorMessage"] = "Only Pending transfers can be edited.";
                    return RedirectToAction("Details", new { id });
                }

                if (!ModelState.IsValid)
                {
                    ViewBag.ShareTypes = await _context.Sharetypes
                        .Where(s => s.CompanyCode == companyCode).ToListAsync();
                    ViewBag.TransferNo = transfer.TransferNo;
                    return View(dto);
                }

                var totalAmount = dto.NumberOfShares * dto.PricePerShare;
                var totalCharges = dto.TransferFee + dto.StampDuty + dto.OtherCharges;
                if (totalCharges > totalAmount)
                    throw new InvalidOperationException("Charges cannot exceed total amount.");

                transfer.TransferorMemberNo = dto.TransferorMemberNo;
                transfer.TransfereeMemberNo = dto.TransfereeMemberNo;
                transfer.SharesCode = dto.SharesCode;
                transfer.NumberOfShares = dto.NumberOfShares;
                transfer.PricePerShare = dto.PricePerShare;
                transfer.TotalAmount = totalAmount;
                transfer.TransferFee = dto.TransferFee;
                transfer.StampDuty = dto.StampDuty;
                transfer.OtherCharges = dto.OtherCharges;
                transfer.TotalCharges = totalCharges;
                transfer.TransferDate = dto.TransferDate;
                transfer.TransferType = dto.TransferType;
                transfer.PaymentMethod = dto.PaymentMethod;
                transfer.PaymentReference = dto.PaymentReference;
                transfer.Remarks = dto.Remarks;
                transfer.ModifiedBy = User.Identity?.Name ?? "SYSTEM";
                transfer.ModifiedAt = DateTime.Now;

                await _context.SaveChangesAsync();

                TempData["SuccessMessage"] = "Transfer updated.";
                return RedirectToAction("Details", new { id });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error editing transfer {Id}", id);
                TempData["ErrorMessage"] = ex.Message;
                ViewBag.ShareTypes = await _context.Sharetypes
                    .Where(s => s.CompanyCode == GetUserCompanyCode()).ToListAsync();
                ViewBag.TransferNo = dto.TransferNo;
                return View(dto);
            }
        }

        //// ============================================================
        //// MEMBER SEARCH API (used by Create/Edit views)
        //// ============================================================
        //[HttpGet]
        //public async Task<IActionResult> SearchMember([FromQuery] string searchTerm, [FromQuery] string companyCode = null)
        //{
        //    try
        //    {
        //        var resolvedCompany = string.IsNullOrWhiteSpace(companyCode) ? GetUserCompanyCode() : companyCode;
        //        if (!string.Equals(resolvedCompany, GetUserCompanyCode(), StringComparison.OrdinalIgnoreCase))
        //        {
        //            return Json(new { success = false, message = "You are not allowed to search another company." });
        //        }

        //        if (string.IsNullOrWhiteSpace(searchTerm) || searchTerm.Trim().Length < 3)
        //        {
        //            return Json(new { success = true, data = new List<object>() });
        //        }

        //        var term = searchTerm.Trim();

        //        var members = await _context.Members
        //            .Where(m => m.CompanyCode == resolvedCompany
        //                     && m.Withdrawn != true
        //                     && m.Archived != true)
        //            .Where(m =>
        //                m.MemberNo.Contains(term) ||
        //                (m.Surname + " " + m.OtherNames).Contains(term) ||
        //                (m.Idno != null && m.Idno.Contains(term)) ||
        //                (m.PhoneNo != null && m.PhoneNo.Contains(term)) ||
        //                (m.MobileNo != null && m.MobileNo.Contains(term)))
        //            .OrderBy(m => m.MemberNo)
        //            .Take(50)
        //            .Select(m => new
        //            {
        //                m.MemberNo,
        //                m.Surname,
        //                m.OtherNames,
        //                FullName = (m.Surname + " " + m.OtherNames).Trim(),
        //                m.Idno,
        //                m.PhoneNo,
        //                m.MobileNo
        //            })
        //            .ToListAsync();

        //        return Json(new { success = true, data = members });
        //    }
        //    catch (Exception ex)
        //    {
        //        _logger.LogError(ex, "Error searching members for share transfer");
        //        return Json(new { success = false, message = ex.Message });
        //    }
        //}

        // ============================================================
        // MEMBER SHARES API (used to display "Available" hint)
        // ============================================================
        [HttpGet]
        public async Task<IActionResult> GetMemberShares(string memberNo, string sharesCode)
        {
            try
            {
                var companyCode = GetUserCompanyCode();
                var s = await _context.Shares
                    .FirstOrDefaultAsync(x => x.MemberNo == memberNo
                                           && x.Sharescode == sharesCode
                                           && x.CompanyCode == companyCode);
                return Json(new { success = true, balance = s?.TotalShares ?? 0 });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = ex.Message });
            }
        }
    }
}
using Microsoft.EntityFrameworkCore;
using SACCOBlockChainSystem.Data;
using SACCOBlockChainSystem.Models;
using SACCOBlockChainSystem.Models.DTOs;

namespace SACCOBlockChainSystem.Services
{
    public interface IShareTransferService
    {
        Task<ShareTransfer> GetTransferByIdAsync(int id);
        Task<List<ShareTransferResponseDTO>> GetPendingTransfersAsync(string companyCode);
        Task<List<ShareTransferResponseDTO>> GetTransfersByStatusAsync(string status, string companyCode);
        Task<List<ShareTransferResponseDTO>> GetTransfersByTransferorAsync(string memberNo, string companyCode);
        Task<List<ShareTransferResponseDTO>> GetTransfersByTransfereeAsync(string memberNo, string companyCode);

        Task<ShareTransfer> CreateAsync(ShareTransferDTO dto, string companyCode, string currentUser);
        Task<ShareTransfer> ApproveAsync(int id, string companyCode, string approvedBy, string? comments);
        Task<ShareTransfer> RejectAsync(int id, string companyCode, string rejectedBy, string reason);
        Task<ShareTransfer> CancelAsync(int id, string companyCode, string cancelledBy, string reason);
        Task<ShareTransfer> CompleteAsync(int id, string companyCode, string completedBy);
    }

    public class ShareTransferService : IShareTransferService
    {
        private readonly ApplicationDbContext _context;
        private readonly ILogger<ShareTransferService> _logger;
        private readonly IBlockchainService _blockchainService;

        public ShareTransferService(
            ApplicationDbContext context,
            ILogger<ShareTransferService> logger,
            IBlockchainService blockchainService)
        {
            _context = context;
            _logger = logger;
            _blockchainService = blockchainService;
        }

        // ============================================================
        // READS
        // ============================================================
        public async Task<ShareTransfer> GetTransferByIdAsync(int id)
        {
            return await _context.ShareTransfers
                .Include(t => t.Transferor)
                .Include(t => t.Transferee)
                .Include(t => t.ShareType)
                .Include(t => t.Approvals)
                .Include(t => t.Documents)
                .FirstOrDefaultAsync(t => t.Id == id);
        }

        public Task<List<ShareTransferResponseDTO>> GetPendingTransfersAsync(string companyCode)
            => GetTransfersByStatusAsync("Pending", companyCode);

        public async Task<List<ShareTransferResponseDTO>> GetTransfersByStatusAsync(string status, string companyCode)
        {
            return await _context.ShareTransfers
                .Where(t => t.CompanyCode == companyCode && t.Status == status)
                .OrderByDescending(t => t.CreatedAt)
                .Select(Project())
                .ToListAsync();
        }

        public async Task<List<ShareTransferResponseDTO>> GetTransfersByTransferorAsync(string memberNo, string companyCode)
        {
            return await _context.ShareTransfers
                .Where(t => t.TransferorMemberNo == memberNo && t.CompanyCode == companyCode)
                .OrderByDescending(t => t.CreatedAt)
                .Select(Project())
                .ToListAsync();
        }

        public async Task<List<ShareTransferResponseDTO>> GetTransfersByTransfereeAsync(string memberNo, string companyCode)
        {
            return await _context.ShareTransfers
                .Where(t => t.TransfereeMemberNo == memberNo && t.CompanyCode == companyCode)
                .OrderByDescending(t => t.CreatedAt)
                .Select(Project())
                .ToListAsync();
        }

        private static System.Linq.Expressions.Expression<Func<ShareTransfer, ShareTransferResponseDTO>> Project()
        {
            return t => new ShareTransferResponseDTO
            {
                Id = t.Id,
                TransferNo = t.TransferNo,
                TransferorMemberNo = t.TransferorMemberNo,
                TransferorName = t.Transferor != null ? (t.Transferor.Surname + " " + t.Transferor.OtherNames) : "",
                TransfereeMemberNo = t.TransfereeMemberNo,
                TransfereeName = t.Transferee != null ? (t.Transferee.Surname + " " + t.Transferee.OtherNames) : "",
                SharesCode = t.SharesCode,
                SharesType = t.ShareType != null ? t.ShareType.SharesType ?? t.SharesCode : t.SharesCode,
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
            };
        }

        // ============================================================
        // CREATE — inserts a Pending transfer. NO shares move yet.
        // ============================================================
        public async Task<ShareTransfer> CreateAsync(ShareTransferDTO dto, string companyCode, string currentUser)
        {
            using var tx = await _context.Database.BeginTransactionAsync();
            try
            {
                // -- Validate members in same company --
                var transferor = await _context.Members
                    .FirstOrDefaultAsync(m => m.MemberNo == dto.TransferorMemberNo && m.CompanyCode == companyCode);
                if (transferor == null)
                    throw new InvalidOperationException($"Transferor {dto.TransferorMemberNo} not found in this company.");
                if (transferor.Withdrawn == true || transferor.Archived == true)
                    throw new InvalidOperationException("Transferor is not an active member.");

                var transferee = await _context.Members
                    .FirstOrDefaultAsync(m => m.MemberNo == dto.TransfereeMemberNo && m.CompanyCode == companyCode);
                if (transferee == null)
                    throw new InvalidOperationException($"Transferee {dto.TransfereeMemberNo} not found in this company.");
                if (transferee.Withdrawn == true || transferee.Archived == true)
                    throw new InvalidOperationException("Transferee is not an active member.");

                if (dto.TransferorMemberNo == dto.TransfereeMemberNo)
                    throw new InvalidOperationException("Transferor and Transferee cannot be the same member.");

                // -- Share type --
                var shareType = await _context.Sharetypes
                    .FirstOrDefaultAsync(s => s.SharesCode == dto.SharesCode && s.CompanyCode == companyCode);
                if (shareType == null)
                    throw new InvalidOperationException($"Share type {dto.SharesCode} not found.");

                // -- Source balance --
                var sourceShare = await _context.Shares
                    .FirstOrDefaultAsync(s => s.MemberNo == dto.TransferorMemberNo
                                           && s.Sharescode == dto.SharesCode
                                           && s.CompanyCode == companyCode);
                decimal sourceBalance = sourceShare?.TotalShares ?? 0;
                if (sourceBalance < dto.NumberOfShares)
                    throw new InvalidOperationException($"Insufficient shares. Available: {sourceBalance:N2}, Requested: {dto.NumberOfShares:N2}.");

                // -- Money --
                decimal totalAmount = dto.NumberOfShares * dto.PricePerShare;
                decimal totalCharges = dto.TransferFee + dto.StampDuty + dto.OtherCharges;
                if (totalCharges < 0) throw new InvalidOperationException("Charges cannot be negative.");
                if (totalCharges > totalAmount)
                    throw new InvalidOperationException($"Total charges (KES {totalCharges:N2}) cannot exceed total amount (KES {totalAmount:N2}).");

                // -- Destination balance --
                var destShare = await _context.Shares
                    .FirstOrDefaultAsync(s => s.MemberNo == dto.TransfereeMemberNo
                                           && s.Sharescode == dto.SharesCode
                                           && s.CompanyCode == companyCode);
                decimal destBalance = destShare?.TotalShares ?? 0;

                // -- Transfer number --
                var transferNo = await GenerateTransferNumberAsync(companyCode);

                // -- Build the transfer (Pending) --
                var transfer = new ShareTransfer
                {
                    TransferNo = transferNo,
                    TransferorMemberNo = dto.TransferorMemberNo,
                    TransfereeMemberNo = dto.TransfereeMemberNo,
                    CompanyCode = companyCode,
                    SharesCode = dto.SharesCode,
                    NumberOfShares = dto.NumberOfShares,
                    PricePerShare = dto.PricePerShare,
                    TotalAmount = totalAmount,
                    TransferDate = dto.TransferDate,
                    TransferType = dto.TransferType,
                    Status = "Pending",
                    TransferorBalanceBefore = sourceBalance,
                    TransferorBalanceAfter = sourceBalance - dto.NumberOfShares,
                    TransfereeBalanceBefore = destBalance,
                    TransfereeBalanceAfter = destBalance + dto.NumberOfShares,
                    PaymentMethod = dto.PaymentMethod,
                    PaymentReference = dto.PaymentReference,
                    TransferFee = dto.TransferFee,
                    StampDuty = dto.StampDuty,
                    OtherCharges = dto.OtherCharges,
                    TotalCharges = totalCharges,
                    TransferDocumentPath = dto.TransferDocumentPath,
                    Remarks = dto.Remarks,
                    CreatedBy = currentUser,
                    CreatedAt = DateTime.Now
                };

                _context.ShareTransfers.Add(transfer);
                await _context.SaveChangesAsync();

                // -- Blockchain (PENDING) --
                var blockchainData = new
                {
                    Action = "SHARE_TRANSFER_CREATED",
                    transfer.TransferNo,
                    transfer.TransferorMemberNo,
                    TransferorName = $"{transferor.Surname} {transferor.OtherNames}",
                    transfer.TransfereeMemberNo,
                    TransfereeName = $"{transferee.Surname} {transferee.OtherNames}",
                    transfer.SharesCode,
                    SharesType = shareType.SharesType,
                    transfer.NumberOfShares,
                    transfer.PricePerShare,
                    transfer.TotalAmount,
                    transfer.TransferFee,
                    transfer.StampDuty,
                    transfer.OtherCharges,
                    transfer.TotalCharges,
                    NetToTransferor = totalAmount - totalCharges,
                    CreatedBy = currentUser,
                    CreatedAt = DateTime.Now
                };

                var blockchainTx = await _blockchainService.CreateAndAddTransactionAsync(
                    "SHARE_TRANSFER_CREATED",
                    transfer.TransferorMemberNo,
                    companyCode,
                    totalAmount,
                    transferNo,
                    blockchainData);

                if (blockchainTx != null)
                {
                    transfer.BlockchainTxId = blockchainTx.TransactionId;
                    await _context.SaveChangesAsync();
                }

                await tx.CommitAsync();
                _logger.LogInformation("Share transfer {TransferNo} created (Pending) by {User}", transferNo, currentUser);
                return transfer;
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }
        }

        // ============================================================
        // APPROVE — moves Pending → Approved. Still NO share movement.
        // ============================================================
        public async Task<ShareTransfer> ApproveAsync(int id, string companyCode, string approvedBy, string? comments)
        {
            using var tx = await _context.Database.BeginTransactionAsync();
            try
            {
                var transfer = await _context.ShareTransfers
                    .FirstOrDefaultAsync(t => t.Id == id && t.CompanyCode == companyCode);

                if (transfer == null) throw new InvalidOperationException("Share transfer not found.");
                if (transfer.Status != "Pending") throw new InvalidOperationException($"Cannot approve transfer in status '{transfer.Status}'.");

                transfer.Status = "Approved";
                transfer.ApprovedBy = approvedBy;
                transfer.ApprovalDate = DateTime.Now;
                transfer.ApprovalComments = comments;
                transfer.ModifiedBy = approvedBy;
                transfer.ModifiedAt = DateTime.Now;

                _context.ShareTransferApprovals.Add(new ShareTransferApproval
                {
                    TransferId = transfer.Id,
                    TransferNo = transfer.TransferNo,
                    CompanyCode = companyCode,
                    ApprovalLevel = "Level1",
                    ApprovalStatus = "Approved",
                    ApprovedBy = approvedBy,
                    ApprovalDate = DateTime.Now,
                    Comments = comments,
                    CreatedAt = DateTime.Now
                });

                await _context.SaveChangesAsync();
                await tx.CommitAsync();

                _logger.LogInformation("Share transfer {TransferNo} approved by {User}", transfer.TransferNo, approvedBy);
                return transfer;
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }
        }

        // ============================================================
        // REJECT — Pending → Rejected. NO share movement.
        // ============================================================
        public async Task<ShareTransfer> RejectAsync(int id, string companyCode, string rejectedBy, string reason)
        {
            using var tx = await _context.Database.BeginTransactionAsync();
            try
            {
                var transfer = await _context.ShareTransfers
                    .FirstOrDefaultAsync(t => t.Id == id && t.CompanyCode == companyCode);

                if (transfer == null) throw new InvalidOperationException("Share transfer not found.");
                if (transfer.Status != "Pending") throw new InvalidOperationException($"Cannot reject transfer in status '{transfer.Status}'.");
                if (string.IsNullOrWhiteSpace(reason)) throw new InvalidOperationException("Reason is required for rejection.");

                transfer.Status = "Rejected";
                transfer.ApprovalComments = reason;
                transfer.ApprovedBy = rejectedBy;
                transfer.ApprovalDate = DateTime.Now;
                transfer.ModifiedBy = rejectedBy;
                transfer.ModifiedAt = DateTime.Now;

                _context.ShareTransferApprovals.Add(new ShareTransferApproval
                {
                    TransferId = transfer.Id,
                    TransferNo = transfer.TransferNo,
                    CompanyCode = companyCode,
                    ApprovalLevel = "Level1",
                    ApprovalStatus = "Rejected",
                    ApprovedBy = rejectedBy,
                    ApprovalDate = DateTime.Now,
                    Comments = reason,
                    CreatedAt = DateTime.Now
                });

                await _context.SaveChangesAsync();
                await tx.CommitAsync();

                _logger.LogInformation("Share transfer {TransferNo} rejected by {User}. Reason: {Reason}", transfer.TransferNo, rejectedBy, reason);
                return transfer;
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }
        }

        // ============================================================
        // CANCEL — Pending or Approved → Cancelled. NO share movement.
        // ============================================================
        public async Task<ShareTransfer> CancelAsync(int id, string companyCode, string cancelledBy, string reason)
        {
            using var tx = await _context.Database.BeginTransactionAsync();
            try
            {
                var transfer = await _context.ShareTransfers
                    .FirstOrDefaultAsync(t => t.Id == id && t.CompanyCode == companyCode);

                if (transfer == null) throw new InvalidOperationException("Share transfer not found.");
                if (transfer.Status != "Pending" && transfer.Status != "Approved")
                    throw new InvalidOperationException($"Cannot cancel transfer in status '{transfer.Status}'.");
                if (string.IsNullOrWhiteSpace(reason)) throw new InvalidOperationException("Reason is required for cancellation.");

                transfer.Status = "Cancelled";
                transfer.ApprovalComments = reason;
                transfer.ModifiedBy = cancelledBy;
                transfer.ModifiedAt = DateTime.Now;

                await _context.SaveChangesAsync();
                await tx.CommitAsync();

                _logger.LogInformation("Share transfer {TransferNo} cancelled by {User}. Reason: {Reason}", transfer.TransferNo, cancelledBy, reason);
                return transfer;
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }
        }

        // ============================================================
        // COMPLETE — Approved → Completed. THIS is where shares move.
        // All 6 tables (Shares, ContribShares, Contribs, Gltransactions,
        // ShareTransfers, BlockchainTransactions) + AuditTrails.
        // ============================================================
        public async Task<ShareTransfer> CompleteAsync(int id, string companyCode, string completedBy)
        {
            using var tx = await _context.Database.BeginTransactionAsync();
            try
            {
                var transfer = await _context.ShareTransfers
                    .FirstOrDefaultAsync(t => t.Id == id && t.CompanyCode == companyCode);

                if (transfer == null) throw new InvalidOperationException("Share transfer not found.");
                if (transfer.Status != "Approved")
                    throw new InvalidOperationException($"Cannot complete transfer in status '{transfer.Status}'. Must be Approved.");

                // Reload related records
                var shareType = await _context.Sharetypes
                    .FirstOrDefaultAsync(s => s.SharesCode == transfer.SharesCode && s.CompanyCode == companyCode);
                if (shareType == null) throw new InvalidOperationException($"Share type {transfer.SharesCode} not found.");

                var transferor = await _context.Members
                    .FirstOrDefaultAsync(m => m.MemberNo == transfer.TransferorMemberNo && m.CompanyCode == companyCode);
                var transferee = await _context.Members
                    .FirstOrDefaultAsync(m => m.MemberNo == transfer.TransfereeMemberNo && m.CompanyCode == companyCode);
                if (transferor == null || transferee == null)
                    throw new InvalidOperationException("Transferor or Transferee no longer exists.");

                // ============================================================
                // 1) SHARES — the source of truth for the app's "share balance"
                // ============================================================
                var sourceShare = await _context.Shares
                    .FirstOrDefaultAsync(s => s.MemberNo == transfer.TransferorMemberNo
                                           && s.Sharescode == transfer.SharesCode
                                           && s.CompanyCode == companyCode);
                if (sourceShare == null)
                    throw new InvalidOperationException("Transferor has no share record for this share type.");
                if (sourceShare.TotalShares < transfer.NumberOfShares)
                    throw new InvalidOperationException($"Transferor's balance changed. Current: {sourceShare.TotalShares:N2}, Required: {transfer.NumberOfShares:N2}.");

                sourceShare.TotalShares -= transfer.NumberOfShares;
                sourceShare.AuditId = completedBy;
                sourceShare.AuditTime = DateTime.Now;
                sourceShare.AuditDateTime = DateTime.Now;
                sourceShare.TransDate = DateTime.Now;

                var destShare = await _context.Shares
                    .FirstOrDefaultAsync(s => s.MemberNo == transfer.TransfereeMemberNo
                                           && s.Sharescode == transfer.SharesCode
                                           && s.CompanyCode == companyCode);
                if (destShare == null)
                {
                    destShare = new Share
                    {
                        MemberNo = transfer.TransfereeMemberNo,
                        Sharescode = transfer.SharesCode,
                        CompanyCode = companyCode,
                        TotalShares = transfer.NumberOfShares,
                        Initshares = transfer.NumberOfShares,
                        TransDate = DateTime.Now,
                        AuditId = completedBy,
                        AuditTime = DateTime.Now,
                        AuditDateTime = DateTime.Now
                    };
                    _context.Shares.Add(destShare);
                }
                else
                {
                    destShare.TotalShares += transfer.NumberOfShares;
                    destShare.AuditId = completedBy;
                    destShare.AuditTime = DateTime.Now;
                    destShare.AuditDateTime = DateTime.Now;
                    destShare.TransDate = DateTime.Now;
                }

                // ============================================================
                // 2) CONTRIBSHARES — the running per-share-type balance
                //    (Used by Savings dashboard, Offset, Guarantees)
                // ============================================================
                bool isShareCapital = shareType.Issharecapital == true;

                var contribFrom = await _context.ContribShares
                    .FirstOrDefaultAsync(cs => cs.MemberNo == transfer.TransferorMemberNo
                                            && cs.Sharescode == transfer.SharesCode
                                            && cs.CompanyCode == companyCode);

                if (contribFrom == null)
                    throw new InvalidOperationException("Transferor's ContribShares row is missing — cannot reconcile ledger.");

                if (isShareCapital)
                {
                    contribFrom.ShareCapitalAmount = Math.Max(0, (contribFrom.ShareCapitalAmount ?? 0) - transfer.NumberOfShares);
                }
                else
                {
                    contribFrom.DepositsAmount = Math.Max(0, (contribFrom.DepositsAmount ?? 0) - transfer.NumberOfShares);
                }
                contribFrom.AuditDateTime = DateTime.Now;

                var contribTo = await _context.ContribShares
                    .FirstOrDefaultAsync(cs => cs.MemberNo == transfer.TransfereeMemberNo
                                            && cs.Sharescode == transfer.SharesCode
                                            && cs.CompanyCode == companyCode);

                if (contribTo == null)
                {
                    contribTo = new ContribShare
                    {
                        MemberNo = transfer.TransfereeMemberNo,
                        Sharescode = transfer.SharesCode,
                        CompanyCode = companyCode,
                        Isharecapital = isShareCapital,
                        AuditId = completedBy,
                        AuditTime = DateTime.Now,
                        AuditDateTime = DateTime.Now,
                        SharescodeNavigation = shareType
                    };
                    if (isShareCapital) contribTo.ShareCapitalAmount = transfer.NumberOfShares;
                    else contribTo.DepositsAmount = transfer.NumberOfShares;
                    _context.ContribShares.Add(contribTo);
                }
                else
                {
                    if (isShareCapital)
                        contribTo.ShareCapitalAmount = (contribTo.ShareCapitalAmount ?? 0) + transfer.NumberOfShares;
                    else
                        contribTo.DepositsAmount = (contribTo.DepositsAmount ?? 0) + transfer.NumberOfShares;
                    contribTo.AuditDateTime = DateTime.Now;
                }

                // ============================================================
                // 3) CONTRIBS — the ledger (negative out, positive in)
                // ============================================================
                var outRow = new Contrib
                {
                    MemberNo = transfer.TransferorMemberNo,
                    CompanyCode = companyCode,
                    Sharescode = transfer.SharesCode,
                    Amount = -transfer.NumberOfShares,
                    ContrDate = DateTime.Now,
                    DepositedDate = DateTime.Now,
                    ReceiptDate = DateTime.Now,
                    ReceiptNo = transfer.TransferNo,
                    TransactionNo = transfer.TransferNo,
                    TransNo = transfer.TransferNo,
                    TransDate = DateTime.Now,
                    TransBy = completedBy,
                    AuditId = completedBy,
                    AuditTime = DateTime.Now,
                    AuditDateTime = DateTime.Now,
                    UserName = completedBy,
                    Posted = "Yes",
                    Locked = "No",
                    Offset = true,
                    Remarks = $"Share Transfer OUT to {transfer.TransfereeMemberNo}",
                    SharesAcc = shareType.SharesAcc,
                    ContraAcc = shareType.SharesAcc
                };
                _context.Contribs.Add(outRow);

                var inRow = new Contrib
                {
                    MemberNo = transfer.TransfereeMemberNo,
                    CompanyCode = companyCode,
                    Sharescode = transfer.SharesCode,
                    Amount = transfer.NumberOfShares,
                    ContrDate = DateTime.Now,
                    DepositedDate = DateTime.Now,
                    ReceiptDate = DateTime.Now,
                    ReceiptNo = transfer.TransferNo,
                    TransactionNo = transfer.TransferNo,
                    TransNo = transfer.TransferNo,
                    TransDate = DateTime.Now,
                    TransBy = completedBy,
                    AuditId = completedBy,
                    AuditTime = DateTime.Now,
                    AuditDateTime = DateTime.Now,
                    UserName = completedBy,
                    Posted = "Yes",
                    Locked = "No",
                    Offset = false,
                    Remarks = $"Share Transfer IN from {transfer.TransferorMemberNo}",
                    SharesAcc = shareType.SharesAcc,
                    ContraAcc = shareType.SharesAcc
                };
                _context.Contribs.Add(inRow);

                // ============================================================
                // 4) GLTRANSACTIONS — double entry
                //    (a) Share balance moves transferor → transferee
                //    (b) Cash from buyer → seller (net of charges)
                //    (c) Cash from buyer → SACCO (fees)
                // ============================================================
                var glEntries = new List<Gltransaction>();

                // (a) Share movement (Dr TransfereeShareLiab / Cr TransferorShareLiab)
                //     Both use the same SharesAcc from Sharetypes → net-zero within the account,
                //     but keeps a clear audit trail with TransferNo as DocumentNo.
                glEntries.Add(new Gltransaction
                {
                    TransDate = DateTime.Now,
                    Amount = transfer.NumberOfShares,
                    DrAccNo = shareType.SharesAcc ?? "SHARE_LIABILITY",
                    CrAccNo = shareType.SharesAcc ?? "SHARE_LIABILITY",
                    Temp = "SHARE_TRANSFER",
                    DocumentNo = transfer.TransferNo,
                    Source = "SHARE_TRANSFER",
                    CompanyCode = companyCode,
                    TransDescript = $"Share transfer {transfer.SharesCode} - {transfer.NumberOfShares:N0} shares from {transfer.TransferorMemberNo} to {transfer.TransfereeMemberNo}",
                    AuditTime = DateTime.Now,
                    AuditId = completedBy,
                    Cash = 0,
                    DocPosted = 1,
                    Dregard = false,
                    Recon = false,
                    TransactionNo = transfer.TransferNo,
                    Module = "SHARE",
                    ReconId = 0,
                    AuditDateTime = DateTime.Now
                });

                // (b) Net cash buyer → seller (only for Sale type)
                if (transfer.TransferType == "Sale" && transfer.TotalAmount - transfer.TotalCharges > 0)
                {
                    glEntries.Add(new Gltransaction
                    {
                        TransDate = DateTime.Now,
                        Amount = transfer.TotalAmount - transfer.TotalCharges,
                        DrAccNo = shareType.ContraAcc ?? "MEMBER_SAVINGS_LIABILITY",   // buyer account debited
                        CrAccNo = shareType.ContraAcc ?? "MEMBER_SAVINGS_LIABILITY",   // seller account credited
                        Temp = "SHARE_TRANSFER_CASH",
                        DocumentNo = transfer.TransferNo,
                        Source = "SHARE_TRANSFER",
                        CompanyCode = companyCode,
                        TransDescript = $"Share sale proceeds - {transfer.TransferNo} - Net to {transfer.TransferorMemberNo}",
                        AuditTime = DateTime.Now,
                        AuditId = completedBy,
                        Cash = 0,
                        DocPosted = 1,
                        Dregard = false,
                        Recon = false,
                        TransactionNo = transfer.TransferNo,
                        Module = "SHARE",
                        ReconId = 0,
                        AuditDateTime = DateTime.Now
                    });
                }

                // (c) Fees buyer → SACCO income
                if (transfer.TransferFee > 0)
                {
                    glEntries.Add(new Gltransaction
                    {
                        TransDate = DateTime.Now,
                        Amount = transfer.TransferFee,
                        DrAccNo = shareType.ContraAcc ?? "MEMBER_SAVINGS_LIABILITY",
                        CrAccNo = "FEE_INCOME_ACCOUNT",
                        Temp = "SHARE_TRANSFER_FEE",
                        DocumentNo = transfer.TransferNo,
                        Source = "SHARE_TRANSFER",
                        CompanyCode = companyCode,
                        TransDescript = $"Transfer fee - {transfer.TransferNo}",
                        AuditTime = DateTime.Now,
                        AuditId = completedBy,
                        Cash = 0,
                        DocPosted = 1,
                        Dregard = false,
                        Recon = false,
                        TransactionNo = transfer.TransferNo,
                        Module = "SHARE",
                        ReconId = 0,
                        AuditDateTime = DateTime.Now
                    });
                }
                if (transfer.StampDuty > 0)
                {
                    glEntries.Add(new Gltransaction
                    {
                        TransDate = DateTime.Now,
                        Amount = transfer.StampDuty,
                        DrAccNo = shareType.ContraAcc ?? "MEMBER_SAVINGS_LIABILITY",
                        CrAccNo = "STAMP_DUTY_PAYABLE",
                        Temp = "SHARE_TRANSFER_STAMP",
                        DocumentNo = transfer.TransferNo,
                        Source = "SHARE_TRANSFER",
                        CompanyCode = companyCode,
                        TransDescript = $"Stamp duty - {transfer.TransferNo}",
                        AuditTime = DateTime.Now,
                        AuditId = completedBy,
                        Cash = 0,
                        DocPosted = 1,
                        Dregard = false,
                        Recon = false,
                        TransactionNo = transfer.TransferNo,
                        Module = "SHARE",
                        ReconId = 0,
                        AuditDateTime = DateTime.Now
                    });
                }
                if (transfer.OtherCharges > 0)
                {
                    glEntries.Add(new Gltransaction
                    {
                        TransDate = DateTime.Now,
                        Amount = transfer.OtherCharges,
                        DrAccNo = shareType.ContraAcc ?? "MEMBER_SAVINGS_LIABILITY",
                        CrAccNo = "OTHER_INCOME_ACCOUNT",
                        Temp = "SHARE_TRANSFER_OTHER",
                        DocumentNo = transfer.TransferNo,
                        Source = "SHARE_TRANSFER",
                        CompanyCode = companyCode,
                        TransDescript = $"Other share transfer charges - {transfer.TransferNo}",
                        AuditTime = DateTime.Now,
                        AuditId = completedBy,
                        Cash = 0,
                        DocPosted = 1,
                        Dregard = false,
                        Recon = false,
                        TransactionNo = transfer.TransferNo,
                        Module = "SHARE",
                        ReconId = 0,
                        AuditDateTime = DateTime.Now
                    });
                }

                _context.Gltransactions.AddRange(glEntries);

                // ============================================================
                // 5) FINALISE ShareTransfers + Blockchain
                // ============================================================
                transfer.Status = "Completed";
                transfer.ModifiedBy = completedBy;
                transfer.ModifiedAt = DateTime.Now;
                transfer.TransferorBalanceBefore = transfer.TransferorBalanceBefore; // unchanged
                transfer.TransferorBalanceAfter = sourceShare.TotalShares ?? 0;
                transfer.TransfereeBalanceBefore = transfer.TransfereeBalanceBefore;
                transfer.TransfereeBalanceAfter = destShare.TotalShares ?? 0;

                await _context.SaveChangesAsync();

                var blockchainData = new
                {
                    Action = "SHARE_TRANSFER_COMPLETED",
                    transfer.TransferNo,
                    transfer.TransferorMemberNo,
                    transfer.TransfereeMemberNo,
                    transfer.SharesCode,
                    transfer.NumberOfShares,
                    transfer.PricePerShare,
                    transfer.TotalAmount,
                    transfer.TransferFee,
                    transfer.StampDuty,
                    transfer.OtherCharges,
                    transfer.TotalCharges,
                    NetToTransferor = transfer.TotalAmount - transfer.TotalCharges,
                    TransferorBalanceAfter = sourceShare.TotalShares,
                    TransfereeBalanceAfter = destShare.TotalShares,
                    CompletedBy = completedBy,
                    CompletedAt = DateTime.Now
                };

                var blockchainTx = await _blockchainService.CreateAndAddTransactionAsync(
                    "SHARE_TRANSFER_COMPLETED",
                    transfer.TransferorMemberNo,
                    companyCode,
                    transfer.TotalAmount,
                    transfer.TransferNo,
                    blockchainData);

                if (blockchainTx != null)
                {
                    transfer.BlockchainTxId = blockchainTx.TransactionId;
                    await _context.SaveChangesAsync();
                }

                await tx.CommitAsync();
                _logger.LogInformation("Share transfer {TransferNo} COMPLETED by {User}. Shares moved.",
                    transfer.TransferNo, completedBy);

                return transfer;
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }
        }

        // ============================================================
        // TRANSFER NUMBER — SHT + yyyyMMdd + 4-digit sequence per company
        // ============================================================
        private async Task<string> GenerateTransferNumberAsync(string companyCode)
        {
            var prefix = "SHT";
            var date = DateTime.Now.ToString("yyyyMMdd");
            var fullPrefix = $"{prefix}{date}";
            var sequence = 1;

            var last = await _context.ShareTransfers
                .Where(t => t.CompanyCode == companyCode && t.TransferNo.StartsWith(fullPrefix))
                .OrderByDescending(t => t.TransferNo)
                .Select(t => t.TransferNo)
                .FirstOrDefaultAsync();

            if (!string.IsNullOrWhiteSpace(last) && last.Length > fullPrefix.Length)
            {
                var tail = last.Substring(fullPrefix.Length);
                if (int.TryParse(tail, out int seq)) sequence = seq + 1;
            }

            return $"{fullPrefix}{sequence:D4}";
        }
    }
}
// Services/CIGMemberService.cs
using Microsoft.EntityFrameworkCore;
using SACCOBlockChainSystem.Data;
using SACCOBlockChainSystem.Models;
using SACCOBlockChainSystem.Models.DTOs;
using System.ComponentModel.DataAnnotations;

namespace SACCOBlockChainSystem.Services
{
    public interface ICIGMemberService
    {
        Task<List<CIGMemberDTO>> GetCIGMembersByCompanyAsync(string companyCode, string? cigCode = null);
        Task<List<CIGMemberDTO>> GetCIGMembersByMemberAsync(string memberNo, string companyCode);
        Task<List<CIGMemberDTO>> GetCIGMembersByCorporateAsync(string corporateMemberNo, string companyCode);
        Task<CIGMemberDTO> CreateCIGMemberAsync(string companyCode, CIGMemberRow row, string user);
        Task<CIGMemberDTO> UpdateCIGMemberAsync(int id, CIGMemberRow row, string user);
        Task<bool> DeleteCIGMemberAsync(int id);
        Task<bool> DeleteCIGMembersByMemberAsync(string memberNo, string companyCode);
        Task<CIGMemberDTO?> GetCIGMemberByIdAsync(int id, string companyCode);
    }

    public class CIGMemberService : ICIGMemberService
    {
        private readonly ApplicationDbContext _context;
        private readonly ILogger<CIGMemberService> _logger;
        private readonly IGIGsService _gigsService;
        private readonly IBlockchainService _blockchainService;

        public CIGMemberService(
            ApplicationDbContext context,
            ILogger<CIGMemberService> logger,
            IGIGsService gigsService,
            IBlockchainService blockchainService)
        {
            _context = context;
            _logger = logger;
            _gigsService = gigsService;
            _blockchainService = blockchainService;
        }

        // ============================================================
        // READ
        // ============================================================

        public async Task<List<CIGMemberDTO>> GetCIGMembersByCompanyAsync(string companyCode, string? cigCode = null)
        {
            var query = _context.CIGmembers
                .Where(cm => cm.companycode == companyCode);

            if (!string.IsNullOrWhiteSpace(cigCode))
                query = query.Where(cm => cm.Coopratecode == cigCode);

            return await query
                .OrderBy(cm => cm.sunname)
                .ThenBy(cm => cm.Othername)
                .Select(cm => MapToDTO(cm))
                .ToListAsync();
        }

        /// <summary>
        /// Returns CIG rows for a given primary MemberNo.
        /// For corporate members this returns the corporate's sub-members.
        /// </summary>
        public async Task<List<CIGMemberDTO>> GetCIGMembersByMemberAsync(string memberNo, string companyCode)
        {
            if (string.IsNullOrWhiteSpace(memberNo))
                return new List<CIGMemberDTO>();

            return await _context.CIGmembers
                .Where(cm => cm.companycode == companyCode && cm.MemberNo == memberNo)
                .OrderBy(cm => cm.sunname)
                .ThenBy(cm => cm.Othername)
                .Select(cm => MapToDTO(cm))
                .ToListAsync();
        }

        /// <summary>
        /// Returns CIG rows where Coopratecode == corporateMemberNo.
        /// Functionally same data as GetCIGMembersByMemberAsync in the corporate
        /// flow (MemberNo == Coopratecode == corporate MemberNo), but exposes
        /// the intent explicitly and still works if the two diverge in future.
        /// </summary>
        public async Task<List<CIGMemberDTO>> GetCIGMembersByCorporateAsync(string corporateMemberNo, string companyCode)
        {
            if (string.IsNullOrWhiteSpace(corporateMemberNo))
                return new List<CIGMemberDTO>();

            return await _context.CIGmembers
                .Where(cm => cm.companycode == companyCode && cm.Coopratecode == corporateMemberNo)
                .OrderBy(cm => cm.sunname)
                .ThenBy(cm => cm.Othername)
                .Select(cm => MapToDTO(cm))
                .ToListAsync();
        }

        public async Task<CIGMemberDTO?> GetCIGMemberByIdAsync(int id, string companyCode)
        {
            var cigMember = await _context.CIGmembers
                .FirstOrDefaultAsync(cm => cm.Id == id && cm.companycode == companyCode);

            return cigMember == null ? null : MapToDTO(cigMember);
        }

        // ============================================================
        // RESOLVE CORPORATE MEMBER (Members table)
        // ============================================================

        /// <summary>
        /// Validates the primary (corporate) member in the Members table
        /// and returns it. Throws if not found or not corporate.
        /// </summary>
        private async Task<Member> ResolveCorporateMemberAsync(string memberNo, string companyCode)
        {
            if (string.IsNullOrWhiteSpace(memberNo))
                throw new ValidationException("Corporate member number is required.");

            var member = await _context.Members
                .FirstOrDefaultAsync(m => m.MemberNo == memberNo && m.CompanyCode == companyCode);

            if (member == null)
                throw new ValidationException(
                    $"Member '{memberNo}' was not found in the Members table for company '{companyCode}'.");

            // Enforce: only corporate members may have CIG sub-members
            var type = (member.MembershipType ?? "").Trim();
            if (!type.Equals("Corporate", StringComparison.OrdinalIgnoreCase))
            {
                throw new ValidationException(
                    $"Member '{memberNo}' is not registered as a Corporate member " +
                    $"(MembershipType = '{member.MembershipType ?? "(none)"}'). " +
                    $"Only corporate members can have CIG sub-members.");
            }

            return member;
        }

        // ============================================================
        // CREATE
        // ============================================================

        public async Task<CIGMemberDTO> CreateCIGMemberAsync(string companyCode, CIGMemberRow row, string user)
        {
            // ---- basic row validation ----
            if (string.IsNullOrWhiteSpace(row.Sunname))
                throw new ValidationException("Surname is required.");
            if (string.IsNullOrWhiteSpace(row.Othername))
                throw new ValidationException("Other Names are required.");
            if (string.IsNullOrWhiteSpace(row.IdNo))
                throw new ValidationException("ID Number is required.");
            if (string.IsNullOrWhiteSpace(row.MemberNo))
                throw new ValidationException("Corporate member number is required on the row.");

            // ---- resolve corporate member from Members table ----
            var corporateMember = await ResolveCorporateMemberAsync(row.MemberNo, companyCode);
            var corporateMemberNo = corporateMember.MemberNo;   // authoritative

            // ---- duplicate IdNo check within the same corporate ----
            var duplicateIdNo = await _context.CIGmembers
                .AnyAsync(cm => cm.IdNo == row.IdNo
                             && cm.companycode == companyCode
                             && cm.MemberNo == corporateMemberNo);

            if (duplicateIdNo)
                throw new InvalidOperationException(
                    $"A CIG member with ID Number '{row.IdNo}' already exists under corporate member '{corporateMemberNo}'.");

            // ---- for the corporate flow: Coopratecode = corporate MemberNo ----
            // A client can still pass a specific CIG code if the corporate wants
            // to be grouped under an existing CIG; otherwise we default to the
            // corporate's own MemberNo (the "corporate == CIG" convention).
            var cigCode = !string.IsNullOrWhiteSpace(row.Coopratecode)
                ? row.Coopratecode.Trim()
                : corporateMemberNo;

            // If it's a corporate's own code, that is the corporate's MemberNo
            // — no need to validate against the CIGs table. Otherwise, validate
            // the referenced CIG exists.
            if (!cigCode.Equals(corporateMemberNo, StringComparison.OrdinalIgnoreCase))
            {
                var cigExists = await _context.CIGs
                    .AnyAsync(c => c.GigCode == cigCode && c.CompanyCode == companyCode);
                if (!cigExists)
                    throw new ValidationException($"CIG code '{cigCode}' is not valid for company '{companyCode}'.");
            }

            await using var dbTransaction = await _context.Database.BeginTransactionAsync();

            try
            {
                var cigMember = new CIGmembers
                {
                    MemberNo = corporateMemberNo,          // Members.MemberNo
                    sunname = row.Sunname.Trim(),
                    Othername = row.Othername.Trim(),
                    IdNo = row.IdNo.Trim(),
                    DOB = row.DOB,
                    Gender = row.Gender,
                    Coopratecode = cigCode,                // == corporateMemberNo in corporate flow
                    companycode = companyCode,
                    AuditId = user,
                    audittime = DateTime.Now
                };

                _context.CIGmembers.Add(cigMember);
                await _context.SaveChangesAsync();

                // ---- blockchain ----
                try
                {
                    var blockchainData = new
                    {
                        Action = "CIG_MEMBER_CREATE",
                        CigMemberId = cigMember.Id,
                        CorporateMemberNo = corporateMemberNo,
                        CorporateMemberName = corporateMember.FullName,
                        Surname = cigMember.sunname,
                        OtherNames = cigMember.Othername,
                        cigMember.IdNo,
                        cigMember.DOB,
                        cigMember.Gender,
                        CigCode = cigMember.Coopratecode,
                        CompanyCode = companyCode,
                        CreatedBy = user,
                        CreatedAt = DateTime.Now
                    };

                    var blockchainTx = await _blockchainService.CreateAndAddTransactionAsync(
                        "CIG_MEMBER_CREATE",
                        corporateMemberNo,
                        companyCode,
                        0,
                        $"CIGM-{cigMember.Id}",
                        blockchainData);

                    if (blockchainTx != null)
                    {
                        cigMember.BlockchainTxId = blockchainTx.TransactionId;
                        await _context.SaveChangesAsync();

                        _logger.LogInformation(
                            "Blockchain tx {TxId} recorded for CIG member {Id} under corporate {MemberNo}",
                            blockchainTx.TransactionId, cigMember.Id, corporateMemberNo);
                    }
                }
                catch (Exception bcEx)
                {
                    _logger.LogError(bcEx,
                        "Blockchain tx failed for CIG member {Id}; row saved without tx id", cigMember.Id);
                }

                await dbTransaction.CommitAsync();

                _logger.LogInformation(
                    "Created CIG member {Id} ({Name}) under corporate {MemberNo} ({CigCode})",
                    cigMember.Id, $"{cigMember.sunname} {cigMember.Othername}",
                    corporateMemberNo, cigMember.Coopratecode);

                return MapToDTO(cigMember);
            }
            catch
            {
                await dbTransaction.RollbackAsync();
                throw;
            }
        }

        // ============================================================
        // UPDATE
        // ============================================================

        public async Task<CIGMemberDTO> UpdateCIGMemberAsync(int id, CIGMemberRow row, string user)
        {
            await using var dbTransaction = await _context.Database.BeginTransactionAsync();

            try
            {
                var cigMember = await _context.CIGmembers.FirstOrDefaultAsync(cm => cm.Id == id);
                if (cigMember == null)
                    throw new InvalidOperationException("CIG member not found.");

                if (string.IsNullOrWhiteSpace(row.Sunname))
                    throw new ValidationException("Surname is required.");
                if (string.IsNullOrWhiteSpace(row.Othername))
                    throw new ValidationException("Other Names are required.");
                if (string.IsNullOrWhiteSpace(row.IdNo))
                    throw new ValidationException("ID Number is required.");

                // Prefer row.MemberNo if given; otherwise keep current
                var corporateMemberNo = !string.IsNullOrWhiteSpace(row.MemberNo)
                    ? row.MemberNo
                    : cigMember.MemberNo;

                if (string.IsNullOrWhiteSpace(corporateMemberNo))
                    throw new ValidationException("Corporate member number is required.");

                var corporateMember = await ResolveCorporateMemberAsync(corporateMemberNo, cigMember.companycode!);

                // Duplicate check (exclude self)
                var duplicateIdNo = await _context.CIGmembers
                    .AnyAsync(cm => cm.IdNo == row.IdNo
                                 && cm.companycode == cigMember.companycode
                                 && cm.MemberNo == corporateMemberNo
                                 && cm.Id != id);

                if (duplicateIdNo)
                    throw new InvalidOperationException(
                        $"A CIG member with ID Number '{row.IdNo}' already exists under member '{corporateMemberNo}'.");

                // Apply
                cigMember.MemberNo = corporateMember.MemberNo;
                cigMember.sunname = row.Sunname.Trim();
                cigMember.Othername = row.Othername.Trim();
                cigMember.IdNo = row.IdNo.Trim();
                cigMember.DOB = row.DOB;
                cigMember.Gender = row.Gender;
                cigMember.AuditId = user;
                cigMember.audittime = DateTime.Now;

                // Coopratecode: if row provides one use it; else keep current;
                // else fall back to corporate MemberNo.
                var newCigCode = !string.IsNullOrWhiteSpace(row.Coopratecode)
                    ? row.Coopratecode.Trim()
                    : (!string.IsNullOrWhiteSpace(cigMember.Coopratecode)
                        ? cigMember.Coopratecode
                        : corporateMember.MemberNo);

                if (!newCigCode.Equals(corporateMember.MemberNo, StringComparison.OrdinalIgnoreCase))
                {
                    var cigExists = await _context.CIGs
                        .AnyAsync(c => c.GigCode == newCigCode && c.CompanyCode == cigMember.companycode);
                    if (!cigExists)
                        throw new ValidationException($"CIG code '{newCigCode}' is not valid for this company.");
                }

                cigMember.Coopratecode = newCigCode;

                await _context.SaveChangesAsync();

                // Blockchain
                try
                {
                    var blockchainData = new
                    {
                        Action = "CIG_MEMBER_UPDATE",
                        CigMemberId = cigMember.Id,
                        CorporateMemberNo = corporateMember.MemberNo,
                        CorporateMemberName = corporateMember.FullName,
                        Surname = cigMember.sunname,
                        OtherNames = cigMember.Othername,
                        cigMember.IdNo,
                        cigMember.DOB,
                        cigMember.Gender,
                        CigCode = cigMember.Coopratecode,
                        CompanyCode = cigMember.companycode,
                        UpdatedBy = user,
                        UpdatedAt = DateTime.Now
                    };

                    var blockchainTx = await _blockchainService.CreateAndAddTransactionAsync(
                        "CIG_MEMBER_UPDATE",
                        corporateMember.MemberNo,
                        cigMember.companycode!,
                        0,
                        $"CIGM-{cigMember.Id}",
                        blockchainData);

                    if (blockchainTx != null)
                    {
                        cigMember.BlockchainTxId = blockchainTx.TransactionId;
                        await _context.SaveChangesAsync();
                    }
                }
                catch (Exception bcEx)
                {
                    _logger.LogError(bcEx,
                        "Blockchain tx failed for CIG member update {Id}", cigMember.Id);
                }

                await dbTransaction.CommitAsync();
                return MapToDTO(cigMember);
            }
            catch
            {
                await dbTransaction.RollbackAsync();
                throw;
            }
        }

        // ============================================================
        // DELETE
        // ============================================================

        public async Task<bool> DeleteCIGMemberAsync(int id)
        {
            await using var dbTransaction = await _context.Database.BeginTransactionAsync();

            try
            {
                var cigMember = await _context.CIGmembers.FindAsync(id);
                if (cigMember == null) return false;

                var snapshot = new
                {
                    Action = "CIG_MEMBER_DELETE",
                    CigMemberId = cigMember.Id,
                    CorporateMemberNo = cigMember.MemberNo,
                    Surname = cigMember.sunname,
                    OtherNames = cigMember.Othername,
                    cigMember.IdNo,
                    cigMember.DOB,
                    cigMember.Gender,
                    CigCode = cigMember.Coopratecode,
                    CompanyCode = cigMember.companycode,
                    DeletedAt = DateTime.Now
                };

                _context.CIGmembers.Remove(cigMember);
                await _context.SaveChangesAsync();

                try
                {
                    var blockchainTx = await _blockchainService.CreateAndAddTransactionAsync(
                        "CIG_MEMBER_DELETE",
                        cigMember.MemberNo ?? "UNKNOWN",
                        cigMember.companycode ?? "UNKNOWN",
                        0,
                        $"CIGM-{snapshot.CigMemberId}",
                        snapshot);

                    if (blockchainTx != null)
                    {
                        _logger.LogInformation(
                            "Blockchain tx {TxId} recorded for CIG member delete {Id}",
                            blockchainTx.TransactionId, snapshot.CigMemberId);
                    }
                }
                catch (Exception bcEx)
                {
                    _logger.LogError(bcEx,
                        "Blockchain tx failed for CIG member delete {Id}", snapshot.CigMemberId);
                }

                await dbTransaction.CommitAsync();
                return true;
            }
            catch
            {
                await dbTransaction.RollbackAsync();
                throw;
            }
        }

        public async Task<bool> DeleteCIGMembersByMemberAsync(string memberNo, string companyCode)
        {
            if (string.IsNullOrWhiteSpace(memberNo)) return false;

            await using var dbTransaction = await _context.Database.BeginTransactionAsync();

            try
            {
                var cigMembers = await _context.CIGmembers
                    .Where(cm => cm.companycode == companyCode && cm.MemberNo == memberNo)
                    .ToListAsync();

                if (cigMembers.Count == 0)
                {
                    await dbTransaction.CommitAsync();
                    return true;
                }

                var snapshots = cigMembers.Select(cm => new
                {
                    CigMemberId = cm.Id,
                    cm.MemberNo,
                    Surname = cm.sunname,
                    OtherNames = cm.Othername,
                    cm.IdNo,
                    cm.DOB,
                    cm.Gender,
                    CigCode = cm.Coopratecode,
                    CompanyCode = cm.companycode
                }).ToList();

                _context.CIGmembers.RemoveRange(cigMembers);
                await _context.SaveChangesAsync();

                try
                {
                    var blockchainTx = await _blockchainService.CreateAndAddTransactionAsync(
                        "CIG_MEMBER_BULK_DELETE",
                        memberNo,
                        companyCode,
                        0,
                        $"CIGM-BULK-{memberNo}",
                        new
                        {
                            Action = "CIG_MEMBER_BULK_DELETE",
                            CorporateMemberNo = memberNo,
                            Count = snapshots.Count,
                            Items = snapshots,
                            DeletedAt = DateTime.Now
                        });

                    if (blockchainTx != null)
                    {
                        _logger.LogInformation(
                            "Blockchain tx {TxId} recorded for bulk CIG delete ({Count} rows) for member {MemberNo}",
                            blockchainTx.TransactionId, snapshots.Count, memberNo);
                    }
                }
                catch (Exception bcEx)
                {
                    _logger.LogError(bcEx,
                        "Blockchain tx failed for bulk CIG delete for member {MemberNo}", memberNo);
                }

                await dbTransaction.CommitAsync();
                return true;
            }
            catch
            {
                await dbTransaction.RollbackAsync();
                throw;
            }
        }

        // ============================================================
        // MAPPER
        // ============================================================

        private static CIGMemberDTO MapToDTO(CIGmembers cm)
        {
            return new CIGMemberDTO
            {
                Id = cm.Id,
                MemberNo = cm.MemberNo ?? "",
                Sunname = cm.sunname ?? "",
                Othername = cm.Othername ?? "",
                IdNo = cm.IdNo ?? "",
                DOB = cm.DOB,
                Gender = cm.Gender,
                Coopratecode = cm.Coopratecode,
                Companycode = cm.companycode,
                AuditId = cm.AuditId,
                Audittime = cm.audittime,
                BlockchainTxId = cm.BlockchainTxId
            };
        }
    }
}
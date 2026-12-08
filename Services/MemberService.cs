using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using SACCOBlockChainSystem.Data;
using SACCOBlockChainSystem.Models;
using SACCOBlockChainSystem.Models.DTOs;
using System.ComponentModel.DataAnnotations;
using System.Security.Claims;

namespace SACCOBlockChainSystem.Services
{
    public interface IMemberService
    {
        Task<MemberResponseDTO> RegisterMemberAsync(MemberRegistrationDTO registration);
        Task<List<Member>> SearchMembersAsync(string searchTerm);
        Task<List<BlockchainTransaction>> GetMemberBlockchainHistoryAsync(string memberNo);
        Task<List<Member>> GetAllMembersAsync();
        Task<decimal> GetShareBalanceAsync(string memberNo);
        Task<MemberDTO> GetMemberDetailsAsync(string memberNo);
        Task<MemberResponseDTO> UpdateMemberAsync(string memberNo, MemberUpdateDTO updateDto);
        Task<decimal> GetMemberShareTypeTotalAsync(string memberNo, string shareTypeCode, string companyCode);
        Task<MembersPerCIGReportViewModel> GetMembersPerCIGReportAsync(string companyCode, string? searchTerm = null, string? statusFilter = null);
    }
    public class MemberService : IMemberService
    {
        private readonly ApplicationDbContext _context;
        private readonly IBlockchainService _blockchainService;
        private readonly IHttpContextAccessor _httpContextAccessor;
        private readonly ILogger<MemberService> _logger;
        private readonly ICompanyContextService _companyContextService;
        private readonly IHttpContextAccessor _httpContextAccesso;
        private readonly AuditTrailService _auditService;
        private readonly ICryptoService _cryptoService;
        private WalletService _walletService;
        private readonly IGIGsService _gigsService;

        public MemberService(
            ApplicationDbContext context,
            IBlockchainService blockchainService,
            ILogger<MemberService> logger,
            IHttpContextAccessor httpContextAccessor,
            AuditTrailService auditService,
            ICryptoService cryptoService,
            WalletService walletService,
            IGIGsService gigsService,
            ICompanyContextService companyContextService)
        {
            _context = context;
            _blockchainService = blockchainService;
            _httpContextAccessor = httpContextAccessor;
            _auditService = auditService;
            _walletService = walletService;
            _logger = logger;
            _cryptoService = cryptoService;
            _gigsService = gigsService;
            _companyContextService = companyContextService;
        }

        public string GetCurrentCompanyCode()
        {
            try
            {
                var user = _httpContextAccessor.HttpContext?.User;
                if (user == null || !user.Identity.IsAuthenticated)
                {
                    _logger.LogWarning("No authenticated user found");
                    return null;
                }

                // Get company code from claims only
                var companyCodeClaim = user.FindFirst("CompanyCode")?.Value;
                if (!string.IsNullOrEmpty(companyCodeClaim))
                {
                    _logger.LogInformation($"Company code from claim: '{companyCodeClaim}'");
                    return companyCodeClaim.Trim();
                }

                _logger.LogWarning("No company code claim found for user");
                return null;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error getting current company code");
                return null;
            }
        }

        public string GetCurrentUserName()
        {
            return _httpContextAccessor.HttpContext?.User?.Identity?.Name;
        }

        public ClaimsPrincipal GetCurrentUserPrincipal()
        {
            return _httpContextAccessor.HttpContext?.User;
        }

        public async Task<MemberResponseDTO> RegisterMemberAsync(MemberRegistrationDTO registration)
        {
            _logger.LogInformation($"Starting member registration for: {registration.Surname} {registration.OtherNames}");

            using var transaction = await _context.Database.BeginTransactionAsync();

            try
            {
                // Validate required fields
                if (string.IsNullOrEmpty(registration.Surname) || string.IsNullOrEmpty(registration.OtherNames))
                {
                    throw new ValidationException("Surname and Other Names are required.");
                }

                if (string.IsNullOrEmpty(registration.IdNo))
                {
                    throw new ValidationException("ID Number is required.");
                }

                // AGE VALIDATION BASED ON MEMBERSHIP TYPE
                if (!string.IsNullOrEmpty(registration.MembershipType))
                {
                    if (registration.MembershipType.Equals("Individual", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!registration.DateOfBirth.HasValue)
                        {
                            throw new ValidationException("Date of Birth is required for Individual members.");
                        }

                        var age = registration.Age ?? CalculateAge(registration.DateOfBirth.Value);

                        if (age < 18)
                        {
                            throw new ValidationException("Individual members must be 18 years or older.");
                        }
                    }
                }

                // Get current user's company code
                var currentCompanyCode = _companyContextService.GetCurrentCompanyCode();
                _logger.LogInformation($"Using company code from current user context: {currentCompanyCode}");

                // Get company name for Employer field
                var company = await _context.Companies
                    .FirstOrDefaultAsync(c => c.CompanyCode == currentCompanyCode);
                registration.Employer = company?.CompanyName ?? currentCompanyCode;

                // Check for duplicate ID number within the same company
                var existingById = await _context.Members
                    .FirstOrDefaultAsync(m => m.Idno == registration.IdNo && m.CompanyCode == currentCompanyCode);

                if (existingById != null)
                {
                    throw new InvalidOperationException($"A member with ID number {registration.IdNo} already exists in company {currentCompanyCode}.");
                }

                // Check for duplicate MemberNo within the same company
                var existingByMemberNo = await _context.Members
                    .FirstOrDefaultAsync(m => m.MemberNo == registration.MemberNo
                                           && m.CompanyCode == currentCompanyCode);

                if (existingByMemberNo != null)
                {
                    throw new InvalidOperationException(
                        $"Member Number '{registration.MemberNo}' already exists in company {currentCompanyCode}. " +
                        $"Please use a different member number.");
                }

                // Check for duplicate phone number if provided
                if (!string.IsNullOrEmpty(registration.PhoneNo))
                {
                    var existingByPhone = await _context.Members
                        .FirstOrDefaultAsync(m => m.PhoneNo == registration.PhoneNo && m.CompanyCode == currentCompanyCode);

                    if (existingByPhone != null)
                    {
                        throw new InvalidOperationException($"Phone number {registration.PhoneNo} is already registered to another member.");
                    }
                }

                //// Check for duplicate email if provided
                //if (!string.IsNullOrEmpty(registration.Email))
                //{
                //    var existingByEmail = await _context.Members
                //        .FirstOrDefaultAsync(m => m.Email == registration.Email && m.CompanyCode == currentCompanyCode);

                //    if (existingByEmail != null)
                //    {
                //        throw new InvalidOperationException($"Email {registration.Email} is already registered to another member.");
                //    }
                //}

                string memberNo = registration.MemberNo;

                if (string.IsNullOrEmpty(memberNo))
                {
                    // This should NEVER happen if controller always provides one
                    // But as a safety net, throw an error
                    throw new InvalidOperationException("Member number is required. Controller must provide a valid member number.");
                }

                _logger.LogInformation($"Using member number from controller: {memberNo}");

                // ============================================================
                // CIG: if not provided, assign the company's default Individual CIG
                // ============================================================
                if (string.IsNullOrWhiteSpace(registration.Cigcode))
                {
                    var individualCig = await _gigsService.GetOrCreateIndividualCigAsync(currentCompanyCode);
                    registration.Cigcode = individualCig.GigCode;
                    _logger.LogInformation(
                        "No CIG selected for member {MemberNo} — auto-assigned Individual CIG '{GigCode}'",
                        registration.MemberNo, registration.Cigcode);
                }

                // Validate the CIG exists for this company (whether user-selected or default)
                var cigExists = await _context.CIGs
                    .AnyAsync(c => c.GigCode == registration.Cigcode && c.CompanyCode == currentCompanyCode);

                if (!cigExists)
                {
                    throw new ValidationException($"Selected CIG group '{registration.Cigcode}' is not valid for this company.");
                }

                //var cigExists = await _context.CIGs
                //    .AnyAsync(c => c.GigCode == registration.Cigcode && c.CompanyCode == currentCompanyCode);

                if (!cigExists)
                {
                    throw new ValidationException($"Selected CIG group '{registration.Cigcode}' is not valid for this company.");
                }


                //if (!string.IsNullOrEmpty(registration.Cigcode))
                //{
                //    var cigExists = await _context.CIGs
                //        .AnyAsync(c => c.GigCode == registration.Cigcode && c.CompanyCode == currentCompanyCode);

                //    if (!cigExists)
                //    {
                //        throw new ValidationException($"Selected CIG group {registration.Cigcode} is not valid for this company.");
                //    }
                //}

                // Get current user info
                var currentUserId = _companyContextService.GetCurrentUserId();
                var currentUserName = _companyContextService.GetCurrentUserName();

                // Create Member record with all fields from DTO
                var member = new Member
                {
                    MemberNo = memberNo,
                    Surname = registration.Surname,
                    OtherNames = registration.OtherNames,
                    FullName = $"{registration.Surname} {registration.OtherNames}".Trim(),
                    Idno = registration.IdNo,
                    PhoneNo = registration.PhoneNo,
                    KraPin = registration.KraPin,
                    Email = registration.Email,
                    EmailAddress = registration.Email,
                    Sex = registration.Gender,
                    Dob = registration.DateOfBirth,
                    Age = registration.Age ?? (registration.DateOfBirth.HasValue ? CalculateAge(registration.DateOfBirth.Value) : (int?)null),
                    Station = registration.Station,
                    Dept = registration.Department,
                    PresentAddr = registration.PresentAddress,
                    Employer = registration.Employer,
                    CompanyCode = currentCompanyCode,
                    Cigcode = registration.Cigcode ?? currentCompanyCode,
                    MembershipType = registration.MembershipType,
                    MemberDescription = registration.RegistrationType,
                    ShareCap = registration.InitialShares,
                    InitShares = registration.InitialShares,
                    Photo = registration.Photo,
                    IdFrontImage = registration.IdFrontImage,  
                    IdBackImage = registration.IdBackImage,
                    RegFormFile = registration.RegFormFile,
                    KraPinFile = registration.KraPinFile,
                    LoanBalance = 0,
                    InterestBalance = 0,
                    Status = 1,  // Active
                    Mstatus = true,
                    Archived = false,
                    Withdrawn = false,
                    Dormant = 0,
                    ApplicDate = registration.RegistrationDate,
                    EffectDate = DateTime.Now,
                    AsAtDate = DateTime.Now,
                    EDate = DateTime.Now,
                    Posted = "Y",
                    AuditId = currentUserName,
                    AuditTime = DateTime.Now,
                    AuditDateTime = DateTime.Now,
                    BlockchainTxId = null
                };

                _logger.LogInformation($"Adding member to database with MemberNo: {memberNo}");
                _context.Members.Add(member);

                // IMPORTANT: Save changes and capture the result
                var saveResult = await _context.SaveChangesAsync();
                _logger.LogInformation($"SaveChangesAsync returned {saveResult} rows affected. Member ID: {member.Id}, MemberNo: {member.MemberNo}");

                // CRITICAL FIX: Check if SaveChangesAsync affected any rows
                if (saveResult <= 0)
                {
                    _logger.LogError("SaveChangesAsync returned 0 rows affected. Member was not saved!");
                    throw new Exception("Failed to save member properly - no rows affected");
                }

                // CRITICAL FIX: After SaveChangesAsync, refresh the entity to ensure we have the generated ID
                if (member.Id == 0)
                {
                    _logger.LogWarning("Member Id is 0 after SaveChanges. Attempting to refresh entity...");

                    // Try to reload the entity from database
                    await _context.Entry(member).ReloadAsync();

                    // If still 0, query for it directly
                    if (member.Id == 0)
                    {
                        var savedMember = await _context.Members
                            .FirstOrDefaultAsync(m => m.MemberNo == memberNo && m.CompanyCode == currentCompanyCode);

                        if (savedMember != null)
                        {
                            member = savedMember;
                            _logger.LogInformation($"Found member via query with ID: {member.Id}");
                        }
                        else
                        {
                            _logger.LogError($"Cannot find member with MemberNo: {memberNo} after save!");
                            throw new Exception("Failed to save member properly - cannot retrieve saved member");
                        }
                    }
                }

                _logger.LogInformation($"Member verified with ID: {member.Id}, MemberNo: {member.MemberNo}");

                // Create wallet for the new member (ONLY ONCE)
                try
                {
                    WalletConfig walletConfig = await _walletService.GetConfigurations(company.CompanyCode);
                    if (walletConfig.EnableWallets == true)
                    {
                        if (walletConfig.AutoAssignWalletOnRegistration == true)
                        {
                            _logger.LogInformation($"Creating wallet for member ID={member.Id}, MemberNo={member.MemberNo}");
                            var walletResult = await _cryptoService.CreateWalletForMemberAsync(member.Id, member.MemberNo, currentCompanyCode);

                            if (walletResult.Success)
                            {
                                _logger.LogInformation($"Wallet created for new member {memberNo}: {walletResult.WalletAddress}");
                                // Refresh member to get updated WalletAddress
                                await _context.Entry(member).ReloadAsync();
                            }
                            else
                            {
                                _logger.LogWarning($"Failed to create wallet for member {memberNo}: {walletResult.Message}");
                            }
                        }
                    }
                    
                }
                catch (Exception walletEx)
                {
                    _logger.LogError(walletEx, $"Error creating wallet for member {memberNo}");
                    // Don't throw - wallet creation shouldn't block member registration
                }

                // Create blockchain transaction
                try
                {
                    var blockchainData = new
                    {
                        MemberNo = memberNo,
                        FullName = $"{registration.Surname} {registration.OtherNames}",
                        IDNo = registration.IdNo,
                        Phone = registration.PhoneNo,
                        KraPin = registration.KraPin,
                        Email = registration.Email,
                        DateOfBirth = registration.DateOfBirth?.ToString("yyyy-MM-dd"),
                        Age = registration.Age,
                        Gender = registration.Gender,
                        Employer = registration.Employer,
                        Station = registration.Station,
                        Department = registration.Department,
                        PresentAddress = registration.PresentAddress,
                        CompanyCode = currentCompanyCode,
                        GroupCig = registration.Cigcode,
                        MembershipType = registration.MembershipType,
                        RegistrationType = registration.RegistrationType,
                        InitialShares = registration.InitialShares,
                        RegistrationDate = registration.RegistrationDate.ToString("yyyy-MM-dd HH:mm:ss"),
                        CreatedBy = currentUserName,
                        CreatedById = currentUserId,
                        Status = "ACTIVE"
                    };

                    _logger.LogInformation($"Creating blockchain transaction for member: {memberNo}");

                    var blockchainTx = await _blockchainService.CreateAndAddTransactionAsync(
                        "MEMBER_REGISTRATION",
                        memberNo,
                        currentCompanyCode,
                        registration.InitialShares,
                        memberNo,
                        blockchainData
                    );

                    if (blockchainTx == null)
                    {
                        _logger.LogWarning("Blockchain transaction creation returned null");
                    }
                    else
                    {
                        member.BlockchainTxId = blockchainTx.TransactionId;
                        await _context.SaveChangesAsync();
                        _logger.LogInformation($"Blockchain transaction ID saved: {blockchainTx.TransactionId}");
                    }
                    

                    await transaction.CommitAsync();
                    _logger.LogInformation($"Transaction committed successfully for member: {memberNo}");

                    return new MemberResponseDTO
                    {
                        MemberNo = memberNo, // Return the SAME member number
                        FullName = $"{registration.Surname} {registration.OtherNames}",
                        Status = "ACTIVE",
                        RegistrationDate = registration.RegistrationDate,
                        BlockchainTxId = member.BlockchainTxId,
                        ShareBalance = registration.InitialShares,
                        Email = registration.Email,
                        Phone = registration.PhoneNo,
                        KraPin = registration.KraPin,
                        RegFormFile = registration.RegFormFile,
                        KraPinFile = registration.KraPinFile,
                        CompanyCode = currentCompanyCode,
                        MembershipType = registration.MembershipType,
                        RegistrationType = registration.RegistrationType
                    };
                }
                catch (Exception blockchainEx)
                {
                    _logger.LogError(blockchainEx, "Error with blockchain transaction, but member was saved to database");
                    // Don't throw - blockchain failure shouldn't rollback member registration
                }

                await transaction.CommitAsync();
                _logger.LogInformation($"Transaction committed successfully for member: {memberNo}");

                return new MemberResponseDTO
                {
                    MemberNo = memberNo,
                    FullName = $"{registration.Surname} {registration.OtherNames}",
                    Status = "ACTIVE",
                    RegistrationDate = registration.RegistrationDate,
                    BlockchainTxId = member.BlockchainTxId,
                    ShareBalance = registration.InitialShares,
                    Email = registration.Email,
                    Phone = registration.PhoneNo,
                    KraPin = registration.KraPin,
                    RegFormFile = registration.RegFormFile,
                    KraPinFile = registration.KraPinFile,
                    CompanyCode = currentCompanyCode,
                    MembershipType = registration.MembershipType,
                    RegistrationType = registration.RegistrationType
                };
            }
            catch (Exception ex)
            {
                try
                {
                    await transaction.RollbackAsync();
                    _logger.LogError(ex, "Transaction rolled back due to error");
                }
                catch (Exception rollbackEx)
                {
                    _logger.LogError(rollbackEx, "Error rolling back transaction");
                }

                // Handle specific exceptions
                if (ex is ValidationException)
                {
                    throw new Exception($"Validation error: {ex.Message}");
                }
                else if (ex is InvalidOperationException)
                {
                    throw new Exception(ex.Message);
                }
                else if (ex.InnerException != null && ex.InnerException.Message.Contains("UNIQUE KEY constraint"))
                {
                    if (ex.InnerException.Message.Contains("IX_Members_Idno"))
                        throw new Exception("Member with this ID number already exists. Please use a different ID number.");
                    else if (ex.InnerException.Message.Contains("IX_Members_PhoneNo"))
                        throw new Exception("Phone number is already registered to another member.");
                    else if (ex.InnerException.Message.Contains("IX_Members_Email"))
                        throw new Exception("Email address is already registered to another member.");
                    else
                        throw new Exception("A member with this information already exists.");
                }
                else if (ex.InnerException != null && ex.InnerException.Message.Contains("PRIMARY KEY"))
                {
                    throw new Exception("Duplicate member number detected. Please try again or contact administrator.");
                }

                throw new Exception($"Error registering member: {ex.Message}");
            }
        }
        public async Task<MemberResponseDTO> UpdateMemberAsync(string memberNo, MemberUpdateDTO updateDto)
        {
            _logger.LogInformation($"Starting member update for: {memberNo}");

            using var transaction = await _context.Database.BeginTransactionAsync();

            try
            {
                var currentCompanyCode = _companyContextService.GetCurrentCompanyCode();
                var currentUserName = _companyContextService.GetCurrentUserName() ?? "SYSTEM";

                // Find the existing member
                var member = await _context.Members
                    .FirstOrDefaultAsync(m => m.MemberNo == memberNo && m.CompanyCode == currentCompanyCode);

                if (member == null)
                {
                    throw new InvalidOperationException($"Member {memberNo} not found.");
                }

                _logger.LogInformation($"Found member: {memberNo}, Current Surname: {member.Surname}");

                // =====================================================
                // MEMBER NUMBER CHANGE — ONLY when the member has NO
                // contributions (Contribs / ContribShares).
                // =====================================================
                if (!string.IsNullOrEmpty(updateDto.MemberNo)
                    && !string.Equals(updateDto.MemberNo.Trim(), memberNo, StringComparison.OrdinalIgnoreCase))
                {
                    var newMemberNo = updateDto.MemberNo.Trim();

                    // 1. Block if the member has any contribution rows.
                    var hasContribs = await _context.Contribs
                        .AnyAsync(c => c.MemberNo == memberNo && c.CompanyCode == currentCompanyCode);

                    var hasContribShares = await _context.ContribShares
                        .AnyAsync(cs => cs.MemberNo == memberNo && cs.CompanyCode == currentCompanyCode);

                    if (hasContribs || hasContribShares)
                    {
                        throw new InvalidOperationException(
                            "Member number cannot be changed because this member already has contributions " +
                            "on record (Contribs / ContribShares). Only members with no contributions can be renumbered.");
                    }

                    // 2. Ensure the new member number is unique in this company.
                    var newNoLower = newMemberNo.ToLowerInvariant();
                    var duplicate = await _context.Members
                        .AnyAsync(m => m.CompanyCode == currentCompanyCode
                                    && m.MemberNo != null
                                    && m.MemberNo.ToLower() == newNoLower
                                    && m.Id != member.Id);

                    if (duplicate)
                    {
                        throw new InvalidOperationException(
                            $"Member number '{newMemberNo}' is already in use by another member in this company.");
                    }

                    // 3. MemberNo is part of the PK of Members (and other tables
                    //    reference it by FK). EF Core will not allow us to change
                    //    a tracked key, so we detach the member first, then update
                    //    the row via direct SQL inside the same transaction.
                    //    Since we've already proven the member has no contributions,
                    //    orphaning is impossible for the two tables that matter.
                    _logger.LogInformation($"Renaming member {memberNo} -> {newMemberNo}");

                    // Detach the tracked entity so EF Core doesn't try to persist
                    // the key change.
                    _context.Entry(member).State = EntityState.Detached;

                    var affected = await _context.Database.ExecuteSqlInterpolatedAsync($@"
                UPDATE [Members]
                   SET [MemberNo] = {newMemberNo}
                 WHERE [Id] = {member.Id}
                   AND [CompanyCode] = {currentCompanyCode}
                   AND [MemberNo] = {memberNo};");

                    if (affected == 0)
                    {
                        throw new InvalidOperationException(
                            "Member number update failed — the row may have changed since it was loaded. " +
                            "Please refresh and try again.");
                    }

                    // Re-load the (now renamed) member so the rest of the update
                    // works against a fresh, tracked instance.
                    member = await _context.Members
                        .FirstOrDefaultAsync(m => m.Id == member.Id && m.CompanyCode == currentCompanyCode);

                    if (member == null)
                    {
                        throw new InvalidOperationException(
                            "Member number was updated but the row could not be reloaded. Please refresh.");
                    }
                }

                // =====================================================
                // UPDATE ID NUMBER
                // =====================================================
                if (!string.IsNullOrEmpty(updateDto.IdNo))
                {
                    var existingWithId = await _context.Members
                        .FirstOrDefaultAsync(m => m.Idno == updateDto.IdNo &&
                                                 m.CompanyCode == currentCompanyCode &&
                                                 m.MemberNo != member.MemberNo);

                    if (existingWithId != null)
                    {
                        throw new InvalidOperationException($"ID Number {updateDto.IdNo} is already registered to another member.");
                    }
                    member.Idno = updateDto.IdNo;
                }

                // =====================================================
                // UPDATE REGISTRATION DATE
                // =====================================================
                if (updateDto.RegistrationDate != default(DateTime) && updateDto.RegistrationDate != DateTime.MinValue)
                {
                    member.ApplicDate = updateDto.RegistrationDate;
                }

                // =====================================================
                // UPDATE EMPLOYER
                // =====================================================
                if (!string.IsNullOrEmpty(updateDto.Employer))
                {
                    member.Employer = updateDto.Employer;
                }

                // =====================================================
                // UPDATE NAME
                // =====================================================
                if (!string.IsNullOrEmpty(updateDto.Surname))
                {
                    member.Surname = updateDto.Surname;
                }

                if (!string.IsNullOrEmpty(updateDto.OtherNames))
                {
                    member.OtherNames = updateDto.OtherNames;
                }

                member.FullName = $"{member.Surname} {member.OtherNames}".Trim();

                // =====================================================
                // UPDATE CONTACT
                // =====================================================
                if (!string.IsNullOrEmpty(updateDto.PhoneNo))
                {
                    member.PhoneNo = updateDto.PhoneNo;
                }

                if (updateDto.KraPin != null)
                {
                    member.KraPin = updateDto.KraPin;
                }

                if (updateDto.Email != null)
                {
                    member.Email = updateDto.Email;
                    member.EmailAddress = updateDto.Email;
                }

                // =====================================================
                // UPDATE PERSONAL DETAILS
                // =====================================================
                if (updateDto.Gender != null) member.Sex = updateDto.Gender;
                if (updateDto.DateOfBirth.HasValue)
                {
                    member.Dob = updateDto.DateOfBirth;
                    member.Age = CalculateAge(updateDto.DateOfBirth.Value);
                }
                if (updateDto.Station != null) member.Station = updateDto.Station;
                if (updateDto.Department != null) member.Dept = updateDto.Department;
                if (updateDto.PresentAddress != null) member.PresentAddr = updateDto.PresentAddress;

                // =====================================================
                // UPDATE MEMBERSHIP SETTINGS
                // =====================================================
                //if (updateDto.Cigcode != null) member.Cigcode = updateDto.Cigcode;
                if (!string.IsNullOrWhiteSpace(updateDto.Cigcode))
                {
                    // User picked a CIG — validate it belongs to the company
                    var cigExists = await _context.CIGs
                        .AnyAsync(c => c.GigCode == updateDto.Cigcode && c.CompanyCode == currentCompanyCode);

                    if (!cigExists)
                        throw new ValidationException($"Selected CIG '{updateDto.Cigcode}' is not valid for this company.");

                    member.Cigcode = updateDto.Cigcode;
                }
                else
                {
                    // No CIG in the DTO — if member has no CIG, default to Individual
                    if (string.IsNullOrWhiteSpace(member.Cigcode))
                    {
                        var individualCig = await _gigsService.GetOrCreateIndividualCigAsync(currentCompanyCode);
                        member.Cigcode = individualCig.GigCode;
                    }
                }

                if (updateDto.MembershipType != null) member.MembershipType = updateDto.MembershipType;
                if (updateDto.RegistrationType != null) member.MemberDescription = updateDto.RegistrationType;

                // =====================================================
                // UPDATE MARITAL STATUS
                // =====================================================
                if (!string.IsNullOrEmpty(updateDto.MaritalStatus))
                {
                    member.Mstatus = updateDto.MaritalStatus.ToUpper() == "MARRIED" ? true :
                                     updateDto.MaritalStatus.ToUpper() == "SINGLE" ? false : member.Mstatus;
                }

                // =====================================================
                // UPDATE STATUS
                // =====================================================
                if (!string.IsNullOrEmpty(updateDto.Status))
                {
                    member.Status = updateDto.Status switch
                    {
                        "Active" => 1,
                        "Withdrawn" => 2,
                        "Deceased" => 3,
                        "Dormant" => 4,
                        "Suspended" => 5,
                        _ => member.Status
                    };
                }

                // =====================================================
                // UPDATE PHOTOS
                // =====================================================
                if (!string.IsNullOrEmpty(updateDto.Photo)) member.Photo = updateDto.Photo;
                if (!string.IsNullOrEmpty(updateDto.IdFrontImage)) member.IdFrontImage = updateDto.IdFrontImage;
                if (!string.IsNullOrEmpty(updateDto.IdBackImage)) member.IdBackImage = updateDto.IdBackImage;
                if (!string.IsNullOrEmpty(updateDto.RegFormFile)) member.RegFormFile = updateDto.RegFormFile;
                if (!string.IsNullOrEmpty(updateDto.KraPinFile)) member.KraPinFile = updateDto.KraPinFile;

                // =====================================================
                // AUDIT FIELDS
                // =====================================================
                member.AuditId = currentUserName;
                member.AuditTime = DateTime.Now;
                member.AuditDateTime = DateTime.Now;

                await _context.SaveChangesAsync();

                // =====================================================
                // BLOCKCHAIN TRANSACTION (optional)
                // =====================================================
                string blockchainTxId = null;
                try
                {
                    var blockchainData = new
                    {
                        MemberNo = member.MemberNo,
                        Action = "UPDATE",
                        UpdatedBy = currentUserName,
                        UpdatedAt = DateTime.Now,
                        Fields = new
                        {
                            IdNo = member.Idno,
                            Surname = member.Surname,
                            OtherNames = member.OtherNames,
                            PhoneNo = member.PhoneNo,
                            Email = member.Email,
                            MembershipType = member.MembershipType,
                            Status = member.Status
                        }
                    };

                    var blockchainTx = await _blockchainService.CreateAndAddTransactionAsync(
                        "MEMBER_UPDATE",
                        member.MemberNo,
                        currentCompanyCode,
                        0,
                        member.MemberNo,
                        blockchainData
                    );

                    if (blockchainTx != null)
                    {
                        blockchainTxId = blockchainTx.TransactionId;
                        member.BlockchainTxId = blockchainTxId;
                        await _context.SaveChangesAsync();
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error recording blockchain update transaction, but member was updated");
                }

                await transaction.CommitAsync();

                return new MemberResponseDTO
                {
                    MemberNo = member.MemberNo,
                    FullName = $"{member.Surname} {member.OtherNames}".Trim(),
                    Status = member.Status switch
                    {
                        1 => "Active",
                        2 => "Withdrawn",
                        3 => "Deceased",
                        4 => "Dormant",
                        5 => "Suspended",
                        _ => "Unknown"
                    },
                    RegistrationDate = member.ApplicDate ?? DateTime.Now,
                    BlockchainTxId = blockchainTxId ?? member.BlockchainTxId,
                    ShareBalance = member.ShareCap ?? 0,
                    Email = member.Email,
                    Phone = member.PhoneNo,
                    KraPin = member.KraPin,      
                    RegFormFile = member.RegFormFile,
                    KraPinFile = member.KraPinFile,
                    Photo = member.Photo,
                    CompanyCode = member.CompanyCode,
                    MembershipType = member.MembershipType,
                    RegistrationType = member.MemberDescription,
                    IsActive = member.Status == 1,
                    Employer = member.Employer,
                };
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync();
                _logger.LogError(ex, $"Error updating member {memberNo}");
                throw new Exception($"Error updating member: {ex.Message}");
            }
        }

        private int CalculateAge(DateTime dateOfBirth)
        {
            var today = DateTime.Today;
            var age = today.Year - dateOfBirth.Year;
            if (dateOfBirth.Date > today.AddYears(-age)) age--;
            return age;
        }        

        public async Task<List<Member>> SearchMembersAsync(string searchTerm)
        {
            var currentCompanyCode = _companyContextService.GetCurrentCompanyCode();

            return await _context.Members
                .Where(m => m.CompanyCode == currentCompanyCode &&
                           (m.MemberNo.Contains(searchTerm) ||
                            m.Surname.Contains(searchTerm) ||
                            m.OtherNames.Contains(searchTerm) ||
                            m.Idno.Contains(searchTerm)))
                .Take(50)
                .ToListAsync();
        }
                
        public async Task<List<BlockchainTransaction>> GetMemberBlockchainHistoryAsync(string memberNo)
        {
            var currentCompanyCode = _companyContextService.GetCurrentCompanyCode();

            return await _blockchainService.GetMemberTransactions(memberNo, currentCompanyCode);
        }

        public async Task<List<Member>> GetAllMembersAsync()
        {
            var currentCompanyCode = _companyContextService.GetCurrentCompanyCode();

            return await _context.Members
                .Where(m => m.CompanyCode == currentCompanyCode && m.Status == 1)
                .OrderBy(m => m.Surname)
                .ToListAsync();
        }

        public async Task<decimal> GetShareBalanceAsync(string memberNo)
        {
            var currentCompanyCode = _companyContextService.GetCurrentCompanyCode();

            var share = await _context.Shares
                .FirstOrDefaultAsync(s => s.MemberNo == memberNo && s.CompanyCode == currentCompanyCode);

            return share?.TotalShares ?? 0;
        }

        /// <summary>
        /// Gets the total contributions for a specific member and share type based on the share type configuration
        /// </summary>
        public async Task<decimal> GetMemberShareTypeTotalAsync(string memberNo, string shareTypeCode, string companyCode)
        {
            var contribShare = await _context.ContribShares
                .FirstOrDefaultAsync(cs => cs.MemberNo == memberNo &&
                                           cs.Sharescode == shareTypeCode &&
                                           cs.CompanyCode == companyCode);

            if (contribShare == null)
            {
                return 0;
            }

            // Get share type details
            var shareType = await _context.Sharetypes
                .FirstOrDefaultAsync(st => st.SharesCode == shareTypeCode && st.CompanyCode == companyCode);

            if (shareType == null)
            {
                return 0;
            }

            // Determine which column to return based on share type characteristics
            string shareTypeName = (shareType.SharesType ?? shareType.SharesCode ?? "").ToLower();

            // Check for REGISTRATION FEE first
            if (shareTypeName.Contains("reg") ||
                shareTypeName.Contains("fee") ||
                shareTypeName.Contains("registration") ||
                (shareType.Issharecapital == false && shareType.UsedToGuarantee == false && shareType.UsedToOffset == false && shareType.Withdrawable == false))
            {
                return contribShare.RegFeeAmount ?? 0;
            }
            // Check for DEPOSIT/SAVINGS
            else if (shareTypeName.Contains("deposit") ||
                     shareTypeName.Contains("savings") ||
                     shareTypeName.Contains("saving") ||
                     (shareType.Withdrawable == true && (shareType.UsedToGuarantee == true || shareType.UsedToOffset == true)))
            {
                return contribShare.DepositsAmount ?? 0;
            }
            // Check for DONOR
            else if (shareTypeName.Contains("donor") || shareTypeName.Contains("donation") || shareTypeName.Contains("gift"))
            {
                return contribShare.Donor ?? 0;
            }
            // Check for LOAN REPAYMENT
            else if (shareTypeName.Contains("loan") || shareTypeName.Contains("repayment"))
            {
                return contribShare.LoanAmount ?? 0;
            }
            // Check for PASSBOOK
            else if (shareTypeName.Contains("passbook") || shareTypeName.Contains("pass book"))
            {
                return contribShare.PassBookAmount ?? 0;
            }
            // Default to SHARE CAPITAL
            else
            {
                return contribShare.ShareCapitalAmount ?? 0;
            }
        }
           

        /// <summary>
        /// Get default debit account from GlSetup (usually Cash or Bank account)
        /// </summary>
        private string GetDefaultDrAccount(string companyCode)
        {
            // Try to find a default Cash account first
            var cashAccount = _context.GlSetup
                .FirstOrDefault(g => g.CompanyCode == companyCode &&
                                    g.Status == true &&
                                    (g.Glaccname != null && g.Glaccname.ToLower().Contains("cash")) &&
                                    g.Type == "ASSET");

            if (cashAccount != null)
            {
                return cashAccount.AccNo;
            }

            // If no cash account, try any asset account
            var assetAccount = _context.GlSetup
                .FirstOrDefault(g => g.CompanyCode == companyCode &&
                                    g.Status == true &&
                                    g.Type == "ASSET");

            if (assetAccount != null)
            {
                return assetAccount.AccNo;
            }

            // Last resort - return a placeholder (but this will fail validation)
            throw new Exception($"No valid debit account found in GL Setup for company {companyCode}. Please configure a cash or asset account.");
        }

        /// <summary>
        /// Validates if a GL account exists in the system
        /// </summary>
        private async Task<bool> ValidateGlAccountExistsAsync(string accountNo, string companyCode)
        {
            return await _context.GlSetup
                .AnyAsync(g => g.AccNo == accountNo &&
                              g.CompanyCode == companyCode &&
                              g.Status == true);
        }

        public async Task<List<GlSetup>> GetGlAccountsAsync(string companyCode)
        {
            return await _context.GlSetup
                .Where(g => g.CompanyCode == companyCode && g.Status == true)
                .ToListAsync();
        }

        public async Task<MembersPerCIGReportViewModel> GetMembersPerCIGReportAsync(string companyCode, string? searchTerm = null, string? statusFilter = null)
        {
            try
            {
                _logger.LogInformation($"Generating Members per CIG Report for company: {companyCode}");

                // 1. Get all CIGs for the company
                var cigsQuery = _context.CIGs
                    .Where(c => c.CompanyCode == companyCode && c.Status == "Active")
                    .OrderBy(c => c.GigName);

                var cigs = await cigsQuery.ToListAsync();

                var report = new MembersPerCIGReportViewModel
                {
                    CompanyCode = companyCode,
                    ReportDate = DateTime.Now,
                    TotalCIGs = cigs.Count,
                    CIGs = new List<CIGReportDTO>()
                };

                // Get company name
                var company = await _context.Companies
                    .FirstOrDefaultAsync(c => c.CompanyCode == companyCode);
                report.CompanyName = company?.CompanyName ?? "SACCO BlockChain System";

                // 2. For each CIG, get its members
                foreach (var cig in cigs)
                {
                    var membersQuery = _context.Members
                        .Where(m => m.CompanyCode == companyCode && m.Cigcode == cig.GigCode);

                    // Apply search filter
                    if (!string.IsNullOrEmpty(searchTerm))
                    {
                        membersQuery = membersQuery.Where(m =>
                            m.MemberNo.Contains(searchTerm) ||
                            (m.Surname + " " + m.OtherNames).Contains(searchTerm) ||
                            m.Idno.Contains(searchTerm) ||
                            m.PhoneNo.Contains(searchTerm) ||
                            m.Email.Contains(searchTerm));
                    }

                    // Apply status filter
                    if (!string.IsNullOrEmpty(statusFilter))
                    {
                        if (statusFilter == "Active")
                        {
                            membersQuery = membersQuery.Where(m => m.Withdrawn != true && m.Archived != true && m.Dormant != 1);
                        }
                        else if (statusFilter == "Inactive")
                        {
                            membersQuery = membersQuery.Where(m => m.Withdrawn == true || m.Archived == true || m.Dormant == 1);
                        }
                    }

                    var members = await membersQuery
                        .OrderBy(m => m.Surname)
                        .ThenBy(m => m.OtherNames)
                        .ToListAsync();

                    var cigReport = new CIGReportDTO
                    {
                        CIGCode = cig.GigCode,
                        CIGName = cig.GigName,
                        ContactPhone = cig.ContactPhone,
                        ContactEmail = cig.ContactEmail,
                        Chairperson = cig.Chairperson,
                        RegistrationDate = cig.RegistrationDate,
                        Status = cig.Status,
                        TotalMembers = members.Count,
                        Members = members.Select(m => new MemberPerCIGDTO
                        {
                            MemberNo = m.MemberNo,
                            FullName = $"{m.Surname ?? ""} {m.OtherNames ?? ""}".Trim(),
                            Surname = m.Surname,
                            OtherNames = m.OtherNames,
                            IdNo = m.Idno,
                            PhoneNo = m.PhoneNo ?? m.MobileNo,
                            Email = m.Email,
                            Gender = m.Sex,
                            Employer = m.Employer,
                            Department = m.Dept,
                            Rank = m.Rank,
                            ShareCapital = m.ShareCap,
                            Status = (m.Withdrawn == true || m.Archived == true || m.Dormant == 1) ? "Inactive" : "Active",
                            JoinedDate = m.ApplicDate ?? m.EffectDate ?? m.ApplicDate,
                            IsActive = m.Withdrawn != true && m.Archived != true && m.Dormant != 1
                        }).ToList()
                    };

                    report.CIGs.Add(cigReport);
                    report.TotalMembers += cigReport.Members.Count;
                    report.ActiveMembers += cigReport.Members.Count(m => m.IsActive == true);
                    report.InactiveMembers += cigReport.Members.Count(m => m.IsActive == false);
                }

                return report;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error generating Members per CIG report");
                throw;
            }
        }

        public async Task<MemberDTO> GetMemberDetailsAsync(string memberNo)
        {
            var currentCompanyCode = _companyContextService.GetCurrentCompanyCode();

            var member = await _context.Members
                .Where(m => m.CompanyCode == currentCompanyCode &&
                           m.MemberNo == memberNo)
                .FirstOrDefaultAsync();
            return new MemberDTO { 
                Id = member.Id,
                CurrentBalance = 0,
                
            FullName = member.FullName,
            KraPin = member.KraPin,
            PhoneNo = member.PhoneNo,
            Idno = member.Idno,
            DateJoined = member.EffectDate,
            RegistrationType = member.MembershipType,
            ShareBalance = 0,
            DateOfBirth = member.Dob,
            Department = member.Dept,
            IsDormant = false,
            LastTransactionDate = DateTime.Now,
            CompanyCode = member.CompanyCode,
            Age = member.Age,
            HomeAddress = member.HomeAddr,
            Email = member.Email,
            Station = member.Station,
            Status = member.Status.ToString(),
            MaritalStatus = member.Mstatus.ToString(),
            MemberNo = member.MemberNo,
            IsActive = true,
            Surname = member.Surname,
            GroupCig = member.Cigcode,
            Gender = member.Sex,
            MembershipType = member.MembershipType,
            
            };
        }
    }
}
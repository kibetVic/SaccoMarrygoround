using Microsoft.EntityFrameworkCore;
using SACCOBlockChainSystem.Data;
using SACCOBlockChainSystem.Models;
using SACCOBlockChainSystem.Models.DTOs;

namespace SACCOBlockChainSystem.Services
{
    public interface IGIGsService
    {
        Task<GIGsResponseDTO> CreateGIGAsync(GIGsDTO gigDto);
        Task<GIGsResponseDTO> UpdateGIGAsync(int id, GIGsDTO gigDto);
        Task<GIGs> GetOrCreateIndividualCigAsync(string companyCode);
        Task<bool> DeleteGIGAsync(int id);
        Task<GIGsResponseDTO> GetGIGByIdAsync(int id);
        Task<GIGsResponseDTO> GetGIGByCodeAsync(string gigCode);
        Task<List<GIGsResponseDTO>> GetAllGIGsAsync(string search = null);
        Task<string> GenerateGIGCodeAsync(string companyCode);
        Task<bool> IsGIGCodeUniqueAsync(string gigCode, string companyCode, int? excludeId = null);
        Task<List<GIGsResponseDTO>> GetGIGsByCompanyAsync(string companyCode);
    }

    public class GIGsService : IGIGsService
    {
        private readonly ApplicationDbContext _context;
        private readonly IBlockchainService _blockchainService;
        private readonly ILogger<GIGsService> _logger;
        private readonly ICompanyContextService _companyContextService;

        public GIGsService(
            ApplicationDbContext context,
            IBlockchainService blockchainService,
            ILogger<GIGsService> logger,
            ICompanyContextService companyContextService)
        {
            _context = context;
            _blockchainService = blockchainService;
            _logger = logger;
            _companyContextService = companyContextService;
        }

        public async Task<GIGsResponseDTO> CreateGIGAsync(GIGsDTO gigDto)
        {
            using var transaction = await _context.Database.BeginTransactionAsync();

            try
            {
                // Get current user's company code from context
                var currentCompanyCode = _companyContextService.GetCurrentCompanyCode();
                var currentUser = _companyContextService.GetCurrentUserName() ?? "SYSTEM";

                _logger.LogInformation($"Creating new GIG for company: {currentCompanyCode}, Name: {gigDto.GigName}");

                // Validate company code exists
                if (string.IsNullOrEmpty(currentCompanyCode))
                {
                    throw new InvalidOperationException("Company code not found for current user.");
                }

                // Set the company code from logged-in user
                gigDto.CompanyCode = currentCompanyCode;

                // Generate GIG code if not provided
                if (string.IsNullOrEmpty(gigDto.GigCode))
                {
                    gigDto.GigCode = await GenerateGIGCodeAsync(currentCompanyCode);
                }

                // Check if GIG code already exists for this company
                if (!await IsGIGCodeUniqueAsync(gigDto.GigCode, currentCompanyCode))
                {
                    throw new InvalidOperationException($"GIG code {gigDto.GigCode} already exists for this company.");
                }

                // Get company name for display
                var company = await _context.Companies
                    .FirstOrDefaultAsync(c => c.CompanyCode == currentCompanyCode);
                var companyName = company?.CompanyName;

                var gig = new GIGs
                {
                    GigCode = gigDto.GigCode,
                    GigName = gigDto.GigName,
                    CompanyCode = currentCompanyCode,
                    ContactPhone = gigDto.ContactPhone,
                    ContactEmail = gigDto.ContactEmail,
                    Chairperson = gigDto.Chairperson,
                    RegistrationDate = gigDto.RegistrationDate ?? DateTime.Now,
                    TotalMembers = gigDto.TotalMembers ?? 0,
                    Status = gigDto.Status ?? "Active",
                    CreatedBy = currentUser,
                    CreatedAt = DateTime.Now
                };

                _context.CIGs.Add(gig);
                await _context.SaveChangesAsync();

                // Create blockchain transaction (don't let it fail the whole operation)
                string blockchainTxId = null;
                try
                {
                    var blockchainData = new
                    {
                        GigId = gig.Id,
                        GigCode = gig.GigCode,
                        GigName = gig.GigName,
                        CompanyCode = currentCompanyCode,
                        CompanyName = companyName,
                        ContactPhone = gig.ContactPhone,
                        ContactEmail = gig.ContactEmail,
                        Chairperson = gig.Chairperson,
                        RegistrationDate = gig.RegistrationDate,
                        TotalMembers = gig.TotalMembers,
                        Action = "CREATE",
                        CreatedBy = currentUser,
                        CreatedAt = DateTime.Now
                    };

                    var blockchainTx = await _blockchainService.CreateAndAddTransactionAsync(
                        "GIG_CREATE",
                        gig.GigCode,
                        currentCompanyCode,
                        0,
                        gig.Id.ToString(),
                        blockchainData);

                    if (blockchainTx != null)
                    {
                        blockchainTxId = blockchainTx.TransactionId;
                        gig.BlockchainTxId = blockchainTxId;
                        await _context.SaveChangesAsync();
                        _logger.LogInformation($"Blockchain transaction recorded for GIG {gig.GigCode}: {blockchainTxId}");
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, $"Failed to record blockchain transaction for GIG {gig.GigCode} - continuing with creation");
                    // Don't throw - GIG was created successfully, just blockchain failed
                }

                await transaction.CommitAsync();

                _logger.LogInformation($"GIG {gig.GigCode} created successfully");

                return MapToResponseDTO(gig, companyName, blockchainTxId);
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync();
                _logger.LogError(ex, "Error creating GIG");
                throw;
            }
        }


        public async Task<GIGsResponseDTO> UpdateGIGAsync(int id, GIGsDTO gigDto)
        {
            using var transaction = await _context.Database.BeginTransactionAsync();

            try
            {
                var currentCompanyCode = _companyContextService.GetCurrentCompanyCode();
                var currentUser = _companyContextService.GetCurrentUserName() ?? "SYSTEM";

                _logger.LogInformation($"Updating GIG ID: {id} for company: {currentCompanyCode}");

                var gig = await _context.CIGs
                    .FirstOrDefaultAsync(g => g.Id == id && g.CompanyCode == currentCompanyCode);

                if (gig == null)
                {
                    throw new InvalidOperationException($"GIG with ID {id} not found for this company.");
                }

                // Store old values for blockchain record
                var oldValues = new
                {
                    gig.GigCode,
                    gig.GigName,
                    gig.ContactPhone,
                    gig.ContactEmail,
                    gig.Chairperson,
                    gig.TotalMembers,
                    gig.Status
                };

                // Get company name for display
                var company = await _context.Companies
                    .FirstOrDefaultAsync(c => c.CompanyCode == currentCompanyCode);
                var companyName = company?.CompanyName;

                // Update GIG details (CompanyCode remains the same)
                gig.GigCode = gigDto.GigCode;
                gig.GigName = gigDto.GigName;
                gig.ContactPhone = gigDto.ContactPhone;
                gig.ContactEmail = gigDto.ContactEmail;
                gig.Chairperson = gigDto.Chairperson;
                gig.RegistrationDate = gigDto.RegistrationDate ?? gig.RegistrationDate;
                gig.TotalMembers = gigDto.TotalMembers ?? gig.TotalMembers;
                gig.Status = gigDto.Status ?? gig.Status;
                gig.ModifiedBy = currentUser;
                gig.ModifiedAt = DateTime.Now;

                await _context.SaveChangesAsync();

                // Create blockchain transaction
                string blockchainTxId = null;
                try
                {
                    var blockchainData = new
                    {
                        GigId = gig.Id,
                        Action = "UPDATE",
                        OldValues = oldValues,
                        NewValues = new
                        {
                            gig.GigCode,
                            gig.GigName,
                            gig.ContactPhone,
                            gig.ContactEmail,
                            gig.Chairperson,
                            gig.TotalMembers,
                            gig.Status
                        },
                        ModifiedBy = currentUser,
                        ModifiedAt = DateTime.Now
                    };

                    var blockchainTx = await _blockchainService.CreateAndAddTransactionAsync(
                        "GIG_UPDATE",
                        gig.GigCode,
                        currentCompanyCode,
                        0,
                        gig.Id.ToString(),
                        blockchainData);

                    if (blockchainTx != null)
                    {
                        blockchainTxId = blockchainTx.TransactionId;
                        gig.BlockchainTxId = blockchainTxId;
                        await _context.SaveChangesAsync();
                        _logger.LogInformation($"Blockchain transaction recorded for GIG update: {blockchainTxId}");
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, $"Failed to record blockchain transaction for GIG update");
                }

                await transaction.CommitAsync();

                _logger.LogInformation($"GIG {gig.GigCode} updated successfully");

                return MapToResponseDTO(gig, companyName, blockchainTxId);
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync();
                _logger.LogError(ex, "Error updating GIG");
                throw;
            }
        }

        public async Task<GIGs> GetOrCreateIndividualCigAsync(string companyCode)
        {
            if (string.IsNullOrWhiteSpace(companyCode))
                throw new ArgumentException("Company code is required", nameof(companyCode));

            // 1) Look for an existing default Individual CIG for this company
            var existing = await _context.CIGs
                .FirstOrDefaultAsync(g => g.CompanyCode == companyCode && g.IsDefault);

            if (existing != null)
                return existing;

            // 2) Get company details so the CIG inherits them
            var company = await _context.Companies
                .AsNoTracking()
                .FirstOrDefaultAsync(c => c.CompanyCode == companyCode);

            // 3) Build a code that is unique per company
            var baseCode = $"IND-{companyCode}".Trim();
            if (baseCode.Length > 50) baseCode = baseCode.Substring(0, 50);

            // In case two threads race, recheck after building code
            var clash = await _context.CIGs
                .FirstOrDefaultAsync(g => g.CompanyCode == companyCode && g.GigCode == baseCode);

            var gigCode = clash == null
                ? baseCode
                : $"{baseCode}-{DateTime.Now:HHmmss}";

            var currentUser = _companyContextService.GetCurrentUserName() ?? "SYSTEM";

            var individualCig = new GIGs
            {
                GigCode = gigCode,
                GigName = "Individual Members",
                CompanyCode = companyCode,
                ContactPhone = company?.Telephone,
                ContactEmail = company?.Email,
                Chairperson = company?.Contactperson,
                RegistrationDate = company?.AuditTime ?? DateTime.Now,
                TotalMembers = 0,
                Status = "Active",
                IsDefault = true,
                CreatedBy = currentUser,
                CreatedAt = DateTime.Now,
                BlockchainTxId = null
            };

            _context.CIGs.Add(individualCig);
            await _context.SaveChangesAsync();

            _logger.LogInformation(
                "Created default Individual CIG '{GigCode}' (Id={Id}) for company {CompanyCode}",
                gigCode, individualCig.Id, companyCode);

            // ============================================================
            // 4) Record the creation on the blockchain
            //    Mirrors how CreateGIGAsync / DeleteGIGAsync do it.
            // ============================================================
            try
            {
                var blockchainData = new
                {
                    GIGId = individualCig.Id,
                    GigCode = individualCig.GigCode,
                    GigName = individualCig.GigName,
                    CompanyCode = individualCig.CompanyCode,
                    ContactPhone = individualCig.ContactPhone,
                    ContactEmail = individualCig.ContactEmail,
                    Chairperson = individualCig.Chairperson,
                    Status = individualCig.Status,
                    IsDefault = individualCig.IsDefault,
                    Action = "CREATE_DEFAULT_INDIVIDUAL",
                    CreatedBy = currentUser,
                    CreatedAt = DateTime.Now
                };

                var blockchainTx = await _blockchainService.CreateAndAddTransactionAsync(
                    "GIG_CREATE",                          // same transaction-type used by CreateGIGAsync
                    individualCig.GigCode,
                    companyCode,
                    0,
                    individualCig.Id.ToString(),
                    blockchainData);

                if (blockchainTx != null)
                {
                    individualCig.BlockchainTxId = blockchainTx.TransactionId;
                    await _context.SaveChangesAsync();

                    _logger.LogInformation(
                        "Blockchain transaction recorded for Individual CIG '{GigCode}': {TxId}",
                        individualCig.GigCode, blockchainTx.TransactionId);
                }
                else
                {
                    _logger.LogWarning(
                        "Blockchain service returned null for Individual CIG '{GigCode}'. " +
                        "DB row saved but BlockchainTxId will be null.",
                        individualCig.GigCode);
                }
            }
            catch (Exception ex)
            {
                // Don't let a blockchain failure roll back the CIG creation.
                // The CIG is already committed and members can use it —
                // only the BlockchainTxId link is missing.
                _logger.LogError(ex,
                    "Failed to record blockchain transaction for default Individual CIG '{GigCode}' (Id={Id})",
                    individualCig.GigCode, individualCig.Id);
            }

            return individualCig;
        }

        public async Task<bool> DeleteGIGAsync(int id)
        {
            using var transaction = await _context.Database.BeginTransactionAsync();

            try
            {
                var currentCompanyCode = _companyContextService.GetCurrentCompanyCode();
                var currentUser = _companyContextService.GetCurrentUserName() ?? "SYSTEM";

                var gig = await _context.CIGs
                    .FirstOrDefaultAsync(g => g.Id == id && g.CompanyCode == currentCompanyCode);

                if (gig == null)
                {
                    throw new InvalidOperationException($"GIG with ID {id} not found for this company.");
                }

                // ============================================================
                // 1) Protect the default Individual CIG — never deletable
                // ============================================================
                if (gig.IsDefault)
                {
                    throw new InvalidOperationException(
                        "The default 'Individual Members' CIG cannot be deleted. " +
                        "It is required for members who are not assigned to a specific CIG.");
                }

                // ============================================================
                // 2) Refuse to delete a CIG that still has members
                //    (otherwise those members would end up orphaned)
                // ============================================================
                var memberCount = await _context.Members
                    .CountAsync(m => m.Cigcode == gig.GigCode
                                  && m.CompanyCode == currentCompanyCode
                                  && (m.Archived == false || m.Archived == null));

                if (memberCount > 0)
                {
                    throw new InvalidOperationException(
                        $"Cannot delete GIG '{gig.GigName}' ({gig.GigCode}) because it still has " +
                        $"{memberCount} member(s). Reassign them to another CIG first.");
                }

                // Store GIG details for blockchain record
                var gigDetails = new
                {
                    gig.Id,
                    gig.GigCode,
                    gig.GigName,
                    gig.CompanyCode,
                    gig.ContactPhone,
                    gig.ContactEmail,
                    gig.Chairperson
                };

                _context.CIGs.Remove(gig);
                await _context.SaveChangesAsync();

                // Create blockchain transaction
                try
                {
                    var blockchainData = new
                    {
                        Action = "DELETE",
                        GIGDetails = gigDetails,
                        DeletedBy = currentUser,
                        DeletedAt = DateTime.Now
                    };

                    var blockchainTx = await _blockchainService.CreateAndAddTransactionAsync(
                        "GIG_DELETE",
                        gig.GigCode,
                        currentCompanyCode,
                        0,
                        gig.Id.ToString(),
                        blockchainData);

                    _logger.LogInformation($"Blockchain transaction recorded for GIG deletion: {blockchainTx?.TransactionId}");
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, $"Failed to record blockchain transaction for GIG deletion");
                }

                await transaction.CommitAsync();

                _logger.LogInformation($"GIG {gig.GigCode} deleted successfully");
                return true;
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync();
                _logger.LogError(ex, "Error deleting GIG");
                throw;
            }
        }

        public async Task<GIGsResponseDTO> GetGIGByIdAsync(int id)
        {
            var currentCompanyCode = _companyContextService.GetCurrentCompanyCode();

            var gig = await _context.CIGs
                .Include(g => g.Company)
                .FirstOrDefaultAsync(g => g.Id == id && g.CompanyCode == currentCompanyCode);

            if (gig == null)
            {
                return null;
            }

            return MapToResponseDTO(gig, gig.Company?.CompanyName, gig.BlockchainTxId);
        }

        public async Task<GIGsResponseDTO> GetGIGByCodeAsync(string gigCode)
        {
            var currentCompanyCode = _companyContextService.GetCurrentCompanyCode();

            var gig = await _context.CIGs
                .Include(g => g.Company)
                .FirstOrDefaultAsync(g => g.GigCode == gigCode && g.CompanyCode == currentCompanyCode);

            if (gig == null)
            {
                return null;
            }

            return MapToResponseDTO(gig, gig.Company?.CompanyName, gig.BlockchainTxId);
        }

        public async Task<List<GIGsResponseDTO>> GetAllGIGsAsync(string search = null)
        {
            var currentCompanyCode = _companyContextService.GetCurrentCompanyCode();

            var query = _context.CIGs
                .Include(g => g.Company)
                .Where(g => g.CompanyCode == currentCompanyCode)
                .AsQueryable();

            if (!string.IsNullOrEmpty(search))
            {
                query = query.Where(g =>
                    g.GigCode.Contains(search) ||
                    (g.GigName != null && g.GigName.Contains(search)) ||
                    (g.ContactPhone != null && g.ContactPhone.Contains(search)) ||
                    (g.ContactEmail != null && g.ContactEmail.Contains(search)) ||
                    (g.Chairperson != null && g.Chairperson.Contains(search)));
            }

            var gigs = await query
                .OrderBy(g => g.GigName)
                .ToListAsync();

            return gigs.Select(g => MapToResponseDTO(g, g.Company?.CompanyName, g.BlockchainTxId)).ToList();
        }

        public async Task<List<GIGsResponseDTO>> GetGIGsByCompanyAsync(string companyCode)
        {
            var gigs = await _context.CIGs
                .Include(g => g.Company)
                .Where(g => g.CompanyCode == companyCode)
                .OrderBy(g => g.GigName)
                .ToListAsync();

            return gigs.Select(g => MapToResponseDTO(g, g.Company?.CompanyName, g.BlockchainTxId)).ToList();
        }

        public async Task<string> GenerateGIGCodeAsync(string companyCode)
        {
            var prefix = "CIG";
            var date = DateTime.Now.ToString("ddHHmmssfff");

            var newCode = $"{prefix}{date}";

            var exists = await _context.CIGs
                .AnyAsync(g => g.GigCode == newCode);

            if (exists)
            {
                await Task.Delay(1);
                return await GenerateGIGCodeAsync(companyCode);
            }

            return newCode;
        }

        public async Task<bool> IsGIGCodeUniqueAsync(string gigCode, string companyCode, int? excludeId = null)
        {
            var query = _context.CIGs.Where(g => g.GigCode == gigCode && g.CompanyCode == companyCode);

            if (excludeId.HasValue)
            {
                query = query.Where(g => g.Id != excludeId.Value);
            }

            return !await query.AnyAsync();
        }

        private GIGsResponseDTO MapToResponseDTO(GIGs gig, string companyName, string blockchainTxId)
        {
            return new GIGsResponseDTO
            {
                Id = gig.Id,
                GigCode = gig.GigCode,
                GigName = gig.GigName,
                CompanyCode = gig.CompanyCode,
                CompanyName = companyName,
                ContactPhone = gig.ContactPhone,
                ContactEmail = gig.ContactEmail,
                Chairperson = gig.Chairperson,
                RegistrationDate = gig.RegistrationDate,
                TotalMembers = gig.TotalMembers,
                Status = gig.Status,
                CreatedBy = gig.CreatedBy,
                CreatedAt = gig.CreatedAt,
                ModifiedBy = gig.ModifiedBy,
                ModifiedAt = gig.ModifiedAt,
                BlockchainTxId = blockchainTxId
            };
        }
    }
}
using iText.Signatures.Validation.Lotl;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SACCOBlockChainSystem.Data;
using SACCOBlockChainSystem.Models;
using SACCOBlockChainSystem.Models.DTOs;
using SACCOBlockChainSystem.Models.ViewModels;
using SACCOBlockChainSystem.Services;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SACCOBlockChainSystem.Controllers
{
    public class AccountController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly ILogger<AccountController> _logger;
        private readonly IUserService _userService;
        private readonly IOtpService _otpService;
        private readonly IUserSessionService _sessionService;
        private readonly IConfiguration _configuration;
        private readonly IHttpClientFactory _httpClientFactory;

        public AccountController(ApplicationDbContext context, IUserService userService, ILogger<AccountController> logger, IOtpService otpService, 
            IUserSessionService sessionService, IConfiguration configuration, IHttpClientFactory httpClientFactory)
        {
            _context = context;
            _userService = userService; 
            _logger = logger;
            _otpService = otpService;
            _sessionService = sessionService;
            _configuration = configuration;
            _httpClientFactory = httpClientFactory;
        }

        private async Task<IActionResult> setMemberSession(string? username)
        {
            var user = await _context.Members
                .AsNoTracking()
                .Where(m => m.MemberNo == username)
                .Select(m => new Member
                {
                    Id = m.Id,
                    MemberNo = m.MemberNo,
                    Surname = m.Surname,
                    OtherNames = m.OtherNames,
                    UserName = m.UserName,
                    Email = m.Email,
                    Employer = m.Employer,
                    CompanyCode = m.CompanyCode,
                    Pin = m.Pin,
                    Status = m.Status,
                    Idno = m.Idno
                })
                .FirstOrDefaultAsync();

            if (user == null)
            {
                TempData["ErrorMessage"] = "Member not found. Please login again.";
                return RedirectToAction("MemberLogin");
            }

            var fullName = $"{user.Surname} {user.OtherNames}".Trim();

            var claims = new List<Claim>
            {
                new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
                new Claim(ClaimTypes.Name, user.UserName ?? user.MemberNo ?? string.Empty),
                new Claim("FullName",       string.IsNullOrEmpty(fullName) ? (user.UserName ?? string.Empty) : fullName),
                new Claim("Email",          user.Email ?? string.Empty),
                new Claim("Employer",       user.Employer ?? "SACCO Member"),
                new Claim("UserId",         user.Id.ToString()),
                new Claim("CompanyCode",    user.CompanyCode ?? "000"),
                new Claim("MemberNo",       user.MemberNo ?? string.Empty),
                new Claim("CompanyName",    user.Employer ?? "SACCO Member"),
                new Claim("UserLoginId",    user.MemberNo ?? string.Empty),
                new Claim("UserGroup",      "Member"),
                new Claim(ClaimTypes.Role,  "Member")
            };

            var claimsIdentity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);

            var authProperties = new AuthenticationProperties
            {
                IsPersistent = false,
                ExpiresUtc = DateTimeOffset.UtcNow.AddHours(2),
                RedirectUri = "/Home/Index"
            };

            await HttpContext.SignInAsync(
                CookieAuthenticationDefaults.AuthenticationScheme,
                new ClaimsPrincipal(claimsIdentity),
                authProperties);

            HttpContext.Session.SetString("MemberNo", user.MemberNo ?? string.Empty);
            HttpContext.Session.SetString("MemberName", string.IsNullOrEmpty(fullName) ? (user.UserName ?? string.Empty) : fullName);
            HttpContext.Session.SetString("CompanyName", user.Employer ?? "SACCO Member");

            _logger.LogInformation($"Member {user.MemberNo} ({user.Employer} - {user.CompanyCode}) logged in successfully.");

            TempData["ErrorMessage"] = null;
            TempData["SuccessMessage"] = null;
            return RedirectToAction("Index", "Home");
        }

        [HttpGet]
        public IActionResult VerifyMember(string? user = null, bool requestpin = false)
        {
            if (user == null)
            {
                return NotFound();
            }

            ViewBag.RequestPin = requestpin;

            user = EncryptionHelper.Decrypt(user);

            // Project ONLY the columns we actually need. Never SELECT * on Members.
            var exists = _context.Members
                .AsNoTracking()
                .Any(m => m.MemberNo == user);

            if (!exists)
            {
                return NotFound();
            }

            var model = new VerifyCodeVm
            {
                Username = user
            };

            return View(model);
        }

        [HttpGet]
        public IActionResult MemberLogin(string? returnUrl = null)
        {
            if (User.Identity.IsAuthenticated)
            {
                return RedirectToAction("MemberIndex", "Home");
            }

            ViewData["ReturnUrl"] = returnUrl;
            return View();
        }


        // GET: /Account/Login
        [HttpGet]
        public IActionResult Login(string? returnUrl = null)
        {
            var hasMessage = TempData["SuccessMessage"] != null
                  || TempData["InfoMessage"] != null
                  || TempData["ErrorMessage"] != null;

            if (User.Identity.IsAuthenticated && !hasMessage)
            {
                return RedirectToAction("Index", "Home");
            }

            ViewData["ReturnUrl"] = returnUrl;
            return View();
        }

        // POST: /Account/Login
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Login(LoginVm model, string? returnUrl = null)
        {
            if (!ModelState.IsValid)
            {
                return View(model);
            }

            try
            {
                if (model.MemberLogin == "false")
                {
                    var hashedPassword = HashPassword(model.Password);

                    // Find user by username + password
                    var user = await _context.UserAccounts1
                        .FirstOrDefaultAsync(u => u.UserName == model.Username && u.Password == hashedPassword);

                    if (user == null)
                    {
                        // ---- failed-attempt bookkeeping (unchanged) ----
                        var failedUser = await _context.UserAccounts1
                            .FirstOrDefaultAsync(u => u.UserName == model.Username);

                        if (failedUser != null)
                        {
                            failedUser.FailedAttempts = (failedUser.FailedAttempts ?? 0) + 1;
                            if (failedUser.FailedAttempts >= 5)
                            {
                                failedUser.IsLocked = true;
                                _logger.LogWarning("Account locked for username: {Username}", model.Username);
                            }
                            await _context.SaveChangesAsync();
                        }

                        ModelState.AddModelError(string.Empty, "Invalid username or password.");
                        return View(model);
                    }

                    // ---- guards (unchanged) ----
                    if (user.IsLocked == true)
                    {
                        ModelState.AddModelError(string.Empty, "Account is locked. Please contact administrator.");
                        return View(model);
                    }

                    if (user.Status?.ToLower() != "active" && user.Userstatus?.ToLower() != "active")
                    {
                        ModelState.AddModelError(string.Empty, "Account is not active. Please contact administrator.");
                        return View(model);
                    }

                    if (user.ApprovalStatus?.ToLower() != "approved")
                    {
                        ModelState.AddModelError(string.Empty, "Account is not approved. Please contact administrator.");
                        return View(model);
                    }

                    if (string.IsNullOrEmpty(user.CompanyCode))
                    {
                        ModelState.AddModelError(string.Empty,
                            "User account is not associated with any company. Please contact administrator.");
                        return View(model);
                    }

                    // ============================================================
                    // NEW: Branch on RequireOtp
                    // ============================================================
                    if (!user.RequireOtp)
                    {
                        // Direct sign-in — no OTP
                        return await CompleteLoginAsync(user, returnUrl, model.RememberMe);
                    }

                    // ---- OTP required ----
                    var otp = GenerateVerificationCode();

                    user.OtpCode = otp;
                    user.OtpExpiry = DateTime.UtcNow.AddMinutes(10);
                    user.OtpAttempts = 0;
                    await _context.SaveChangesAsync();

                    // Stash pending-login context in session (cookie not yet issued)
                    HttpContext.Session.SetString("PendingLogin_UserId", user.UserId.ToString());
                    HttpContext.Session.SetString("PendingLogin_ReturnUrl", returnUrl ?? string.Empty);
                    HttpContext.Session.SetString("PendingLogin_RememberMe", model.RememberMe ? "1" : "0");

                    // Send the OTP
                    var emailService = HttpContext.RequestServices.GetService<IEmailService>();
                    bool sent = false;
                    if (emailService != null)
                    {
                        sent = await emailService.SendMemberVerificationCodeAsync(
                            user.Email!, user.UserName!, otp);
                    }

                    if (sent)
                    {
                        TempData["SuccessMessage"] =
                            $"A verification code was sent to {MaskEmail(user.Email!)}. It expires in 10 minutes.";
                    }
                    else
                    {
                        // DEV fallback — email service not configured / failed
                        _logger.LogWarning(
                            "OTP email failed for {UserName}. OTP={Otp}", user.UserName, otp);
                        TempData["SuccessMessage"] =
                            $"[DEV MODE] Verification code: {otp}";
                    }

                    return RedirectToAction("LoginOtp");
                }
                else
                {
                    // Try MemberNo first, then Idno. Select ONLY the columns we actually use.
                    var user = await _context.Members
                        .AsNoTracking()
                        .Where(m => m.MemberNo == model.Username)
                        .Select(m => new Member
                        {
                            Id = m.Id,
                            MemberNo = m.MemberNo,
                            Surname = m.Surname,
                            OtherNames = m.OtherNames,
                            UserName = m.UserName,
                            Email = m.Email,
                            Employer = m.Employer,
                            CompanyCode = m.CompanyCode,
                            Pin = m.Pin,
                            Status = m.Status,
                            Idno = m.Idno
                        })
                        .FirstOrDefaultAsync();

                    if (user == null)
                    {
                        user = await _context.Members
                            .AsNoTracking()
                            .Where(m => m.Idno == model.Username)
                            .Select(m => new Member
                            {
                                Id = m.Id,
                                MemberNo = m.MemberNo,
                                Surname = m.Surname,
                                OtherNames = m.OtherNames,
                                UserName = m.UserName,
                                Email = m.Email,
                                Employer = m.Employer,
                                CompanyCode = m.CompanyCode,
                                Pin = m.Pin,
                                Status = m.Status,
                                Idno = m.Idno
                            })
                            .FirstOrDefaultAsync();
                    }

                    if (user == null)
                    {
                        ModelState.AddModelError(string.Empty, "Invalid username or member.");
                        return View(model);
                    }

                    if (!string.IsNullOrEmpty(user.Pin))
                    {
                        HttpContext.Session.SetString($"PinSetFor_{model.Username}", "false");
                        return Redirect("/Account/VerifyMember?requestpin=true&user=" + EncryptionHelper.Encrypt(user.MemberNo));
                    }
                    else
                    {
                        return await SendCode(user);
                    }
                }
                // Hash the password for comparison

            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error during login");
                ModelState.AddModelError(string.Empty, "An error occurred during login. Please try again.");
                return View(model);
            }
        }

        // ============================================================
        // Shared sign-in helper — used by both direct login and OTP login
        // ============================================================
        private async Task<IActionResult> CompleteLoginAsync(
            UserAccounts1 user,
            string? returnUrl,
            bool rememberMe)
        {
            var company = await _context.Companies
                .FirstOrDefaultAsync(c => c.CompanyCode == user.CompanyCode);

            var companyName = company?.CompanyName ?? "Unknown Company";

            // Reset failure / OTP counters
            user.FailedAttempts = 0;
            user.OtpAttempts = 0;
            user.OtpCode = null;
            user.OtpExpiry = null;
            await _context.SaveChangesAsync();

            var claims = new List<Claim>
            {
                new Claim(ClaimTypes.NameIdentifier, user.UserId.ToString()),
                new Claim(ClaimTypes.Name,           user.UserName ?? string.Empty),
                new Claim("FullName",                user.UserName ?? string.Empty),
                new Claim("Email",                   user.Email ?? string.Empty),
                new Claim("UserId",                  user.UserId.ToString()),
                new Claim("CompanyCode",             user.CompanyCode ?? "000"),
                new Claim("CompanyName",             companyName),
                new Claim("UserLoginId",             user.UserLoginId ?? string.Empty)
            };

            if (!string.IsNullOrEmpty(user.UserGroup))
            {
                claims.Add(new Claim("UserGroup", user.UserGroup));
                claims.Add(new Claim(ClaimTypes.Role, user.UserGroup));
            }

            if (!string.IsNullOrEmpty(user.Department))
                claims.Add(new Claim("Department", user.Department));

            if (!string.IsNullOrEmpty(user.MemberNo))
                claims.Add(new Claim("MemberNo", user.MemberNo));

            if (!string.IsNullOrEmpty(user.Branchcode))
                claims.Add(new Claim("BranchCode", user.Branchcode));

            var claimsIdentity = new ClaimsIdentity(
                claims, CookieAuthenticationDefaults.AuthenticationScheme);

            var authProperties = new AuthenticationProperties
            {
                IsPersistent = rememberMe,
                ExpiresUtc = rememberMe
                    ? DateTimeOffset.UtcNow.AddDays(30)
                    : DateTimeOffset.UtcNow.AddHours(2),
                RedirectUri = returnUrl ?? "/Home/Index"
            };

            await HttpContext.SignInAsync(
                CookieAuthenticationDefaults.AuthenticationScheme,
                new ClaimsPrincipal(claimsIdentity),
                authProperties);

            // Session record
            var userSession = await _sessionService.CreateSessionAsync(
                userId: user.UserId.ToString(),
                userName: user.UserName ?? string.Empty,
                companyCode: user.CompanyCode ?? "000",
                companyName: companyName,
                userGroup: user.UserGroup ?? "Member");

            if (userSession != null)
            {
                HttpContext.Session.SetString("CurrentSessionId", userSession.SessionId.ToString());
                _logger.LogInformation("User session created with ID: {SessionId}", userSession.SessionId);
            }

            _logger.LogInformation(
                "User {UserName} (Company: {CompanyName} - {CompanyCode}) logged in successfully.",
                user.UserName, companyName, user.CompanyCode);

            if (!string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl))
                return Redirect(returnUrl);

            return RedirectToAction("Index", "Home");
        }

        // ============================================================
        // GET: /Account/LoginOtp — OTP entry screen
        // ============================================================
        [HttpGet]
        public async Task<IActionResult> LoginOtp()
        {
            var userIdStr = HttpContext.Session.GetString("PendingLogin_UserId");
            if (string.IsNullOrEmpty(userIdStr) || !int.TryParse(userIdStr, out var userId))
            {
                TempData["ErrorMessage"] = "Your session expired. Please sign in again.";
                return RedirectToAction("Login");
            }

            var user = await _context.UserAccounts1
                .AsNoTracking()
                .FirstOrDefaultAsync(u => u.UserId == userId);

            if (user == null)
            {
                TempData["ErrorMessage"] = "User not found. Please sign in again.";
                return RedirectToAction("Login");
            }

            var model = new VerifyCodeVm
            {
                Username = user.UserName ?? string.Empty,
                // Mask here — the view never sees the full address
                Email = MaskEmail(user.Email ?? string.Empty)
            };

            return View(model);
        }

        // ============================================================
        // POST: /Account/LoginOtp — verify OTP then sign in
        // ============================================================
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> LoginOtp(VerifyCodeVm model)
        {
            // ---- Pull pending-login context first (needed in every branch) ----
            var userIdStr = HttpContext.Session.GetString("PendingLogin_UserId");
            if (string.IsNullOrEmpty(userIdStr) || !int.TryParse(userIdStr, out var userId))
            {
                TempData["ErrorMessage"] = "Your session expired. Please sign in again.";
                return RedirectToAction("Login");
            }

            var user = await _context.UserAccounts1
                .FirstOrDefaultAsync(u => u.UserId == userId);

            if (user == null)
            {
                TempData["ErrorMessage"] = "User not found. Please sign in again.";
                return RedirectToAction("Login");
            }

            // ---- Helper to re-hydrate the masked email for the view ----
            // (used on every path that returns View(model))
            void RehydrateMaskedEmail()
            {
                model.Email = MaskEmail(user.Email ?? string.Empty);
                model.Username = user.UserName ?? string.Empty;
            }

            // ---- Model-state guard ----
            if (!ModelState.IsValid)
            {
                RehydrateMaskedEmail();
                return View(model);
            }

            // ---- OTP must exist on the row ----
            if (string.IsNullOrEmpty(user.OtpCode) || user.OtpExpiry == null)
            {
                TempData["ErrorMessage"] = "No pending verification code. Please sign in again.";
                return RedirectToAction("Login");
            }

            // ---- Expiry check ----
            if (user.OtpExpiry.Value < DateTime.UtcNow)
            {
                user.OtpCode = null;
                user.OtpExpiry = null;
                user.OtpAttempts = 0;
                await _context.SaveChangesAsync();

                TempData["ErrorMessage"] = "The verification code has expired. Please sign in again.";
                return RedirectToAction("Login");
            }

            // ---- Verify ----
            if (!string.Equals(user.OtpCode, model.Code?.Trim(), StringComparison.Ordinal))
            {
                user.OtpAttempts += 1;

                if (user.OtpAttempts >= 5)
                {
                    user.OtpCode = null;
                    user.OtpExpiry = null;
                    user.OtpAttempts = 0;
                    user.IsLocked = true;
                    await _context.SaveChangesAsync();

                    _logger.LogWarning(
                        "Account {UserName} locked after too many OTP attempts.", user.UserName);

                    TempData["ErrorMessage"] =
                        "Too many incorrect attempts. Your account has been locked. Please contact the administrator.";
                    return RedirectToAction("Login");
                }

                await _context.SaveChangesAsync();

                ModelState.AddModelError("Code",
                    $"Invalid code. You have {5 - user.OtpAttempts} attempt(s) left.");

                RehydrateMaskedEmail();
                return View(model);
            }

            // ---- Success: pull pending context, clear it, then finalise ----
            var returnUrl = HttpContext.Session.GetString("PendingLogin_ReturnUrl");
            var rememberMe = HttpContext.Session.GetString("PendingLogin_RememberMe") == "1";

            HttpContext.Session.Remove("PendingLogin_UserId");
            HttpContext.Session.Remove("PendingLogin_ReturnUrl");
            HttpContext.Session.Remove("PendingLogin_RememberMe");

            // CompleteLoginAsync resets OtpCode / OtpExpiry / OtpAttempts and signs in
            return await CompleteLoginAsync(user, returnUrl, rememberMe);
        }












        private async Task<RedirectToActionResult> SendCode(Member user)
        {
            if (user.Status?.ToString() != "1" )
            {
                TempData["ErrorMessage"] = "Your account is not active. Please contact administrator.";
                return RedirectToAction("MemberLogin");
            }

            // Generate 6-digit verification code
            var verificationCode = GenerateVerificationCode();

            // Store code with expiration (10 minutes from now)
            var codeExpiry = DateTime.Now.AddMinutes(10);

            // Store in TempData or Session (TempData is short-lived, use Session for better persistence)
            HttpContext.Session.SetString($"ResetCode_{user.MemberNo}", verificationCode);
            HttpContext.Session.SetString($"ResetCodeExpiry_{user.MemberNo}", codeExpiry.ToString("O"));

            // Store username for next steps
            TempData["ResetUsername"] = user.MemberNo;

            var emailService = HttpContext.RequestServices.GetService<IEmailService>();
                if (emailService != null)
                {
                    var emailSent = await emailService.SendMemberVerificationCodeAsync(user.Email, user.UserName, verificationCode);

                    if (emailSent)
                    {
                        TempData["SuccessMessage"] = $"Verification code sent to {MaskEmail(user.Email)}. Please check your email.";
                        return RedirectToAction("VerifyMember", new { requestpin=false,user = EncryptionHelper.Encrypt(user.MemberNo) });
                    }
                    else
                    {
                        TempData["ErrorMessage"] = "Failed to send verification email. Please try again later.";
                        return RedirectToAction("MemberLogin");
                    }
                }
                else
                {
                    // For development/testing - show code on screen
                    _logger.LogWarning($"Email service not configured. Verification code for {user.MemberNo}: {verificationCode}");
                    TempData["SuccessMessage"] = $"[DEV MODE] Verification code: {verificationCode}";
                    return RedirectToAction("VerifyMember", new { requestpin=false,user = EncryptionHelper.Encrypt(user.MemberNo) });
                }
        }

        // GET: /Account/Signup
        [HttpGet]
        public async Task<IActionResult> Signup()
        {
            if (User.Identity.IsAuthenticated)
            {
                return RedirectToAction("Index", "Blockchain");
            }

            await LoadCompanies();

            var model = new SignupVm
            {
                AvailableUserGroups = GetUserGroups()
            };

            return View(model);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Signup(SignupVm model)
        {
            // Debug: Log what's being received
            _logger.LogInformation("=== SIGNUP ATTEMPT ===");
            _logger.LogInformation($"Username: {model.UserName}");
            _logger.LogInformation($"Email: {model.Email}");
            _logger.LogInformation($"CompanyCode: {model.CompanyCode}");
            _logger.LogInformation($"ModelState.IsValid: {ModelState.IsValid}");

            if (!ModelState.IsValid)
            {
                _logger.LogWarning("Model validation failed!");
                foreach (var key in ModelState.Keys)
                {
                    var errors = ModelState[key].Errors;
                    if (errors.Any())
                    {
                        _logger.LogWarning($"  {key}: {string.Join(", ", errors.Select(e => e.ErrorMessage))}");
                    }
                }

                await LoadCompanies();
                return View(model);
            }

            // --- Reject attempts to assign Super Admin by anyone who isn't one ---
            var currentRole = User.FindFirstValue(ClaimTypes.Role);
            var currentGroup = User.FindFirstValue("UserGroup");

            bool isSuperAdmin =
                currentRole == "Super Admin" || currentGroup == "Super Admin" ||
                currentRole == "SuperAdmin" || currentGroup == "SuperAdmin";

            if (!isSuperAdmin &&
                (string.Equals(model.UserGroup, "Super Admin", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(model.UserGroup, "SuperAdmin", StringComparison.OrdinalIgnoreCase)))
            {
                TempData["ErrorMessage"] = "You are not allowed to assign the Super Admin role.";
                return RedirectToAction("Index");
            }

            try
            {
                // Validate company exists
                var company = await _context.Companies
                .FirstOrDefaultAsync(c => c.CompanyCode == model.CompanyCode && c.Project == true);

                if (company == null)
                {
                    ModelState.AddModelError("CompanyCode", "Selected company is not available.");
                    await LoadCompanies();
                    return View(model);
                }

                // Check for duplicate username
                var existingUser = await _context.UserAccounts1
                .FirstOrDefaultAsync(u => u.UserName == model.UserName);

                if (existingUser != null)
                {
                    ModelState.AddModelError("UserName", "Username already exists.");
                    await LoadCompanies();
                    return View(model);
                }

                // Check for duplicate email
                if (!string.IsNullOrEmpty(model.Email))
                {
                    var existingEmail = await _context.UserAccounts1
                    .FirstOrDefaultAsync(u => u.Email == model.Email);

                    if (existingEmail != null)
                    {
                        ModelState.AddModelError("Email", "Email already registered.");
                        await LoadCompanies();
                        return View(model);
                    }
                }


                // Create the new user
                var user = new UserAccounts1
                {
                    UserName = model.UserName.Trim(),
                    UserLoginId = GenerateUserLoginId(model.UserName),
                    Password = HashPassword(model.Password),
                    Email = model.Email?.Trim(),
                    Phone = model.Phone?.Trim(),
                    PhoneNo = model.Phone?.Trim(),
                    //MemberNo = model.MemberNo?.Trim(),
                    Department = model.Department?.Trim(),
                    SubCounty = model.SubCounty?.Trim(),
                    Ward = model.Ward?.Trim(),
                    DateCreated = DateTime.Now,
                    Status = "Pending",
                    Userstatus = "Pending",
                    ApprovalStatus = "Pending",
                    FailedAttempts = 0,
                    IsLocked = false,
                    PasswordStatus = "Active",
                    PassExpire = "No",
                    UserGroup = string.IsNullOrEmpty(model.UserGroup) ? "Member" : model.UserGroup,
                    Cigcode = company.Cigcode,
                    CompanyCode = model.CompanyCode,
                    Branchcode = company.Cigcode ?? model.CompanyCode,
                    Superuser = 0,
                    Authorize = false,
                    Count = 0
                };

                // Save to database
                _context.UserAccounts1.Add(user);
                await _context.SaveChangesAsync();

                _logger.LogInformation($"SUCCESS: User '{user.UserName}' created with ID: {user.UserId}");

                TempData["SuccessMessage"] = $"Registration successful! Your account is pending approval for {company.CompanyName}. You will be notified once approved.";
                return RedirectToAction("Login");
            }
            catch (DbUpdateException dbEx)
            {
                _logger.LogError(dbEx, "Database error during signup");
                ModelState.AddModelError(string.Empty, "A database error occurred. Please try again.");

                if (dbEx.InnerException != null)
                {
                    _logger.LogError($"Inner exception: {dbEx.InnerException.Message}");
                }

                await LoadCompanies();
                return View(model);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unexpected error during signup");
                ModelState.AddModelError(string.Empty, "An unexpected error occurred. Please try again.");
                await LoadCompanies();
                return View(model);
            }
        }


        //  distinct roles list (no duplicates within this list)
        private List<string> GetUserGroups()
        {
            return new List<string>
            {
                "Member",
                "Teller",
                "Administrator",         
                "System Admin",          
                "Loan Officer",
                "Auditor",
                "Book Keeper",
                "Finance Officer",
                "Board Member",
                "Staff"
            };
        }

        // Helper method to check if a role is a "System User" (privileged)
        private bool IsSystemUserRole(string userGroup)
        {
            var systemRoles = new List<string>
            {
                "Administrator",
                "System Admin",
                "Super Admin"  
            };
            return systemRoles.Contains(userGroup);
        }

        // Helper method to count system users in a company
        private async Task<int> CountSystemUsersByCompanyAsync(string companyCode)
        {
            var users = await _context.UserAccounts1
                .Where(u => u.CompanyCode == companyCode)
                .ToListAsync();

            return users.Count(u => IsSystemUserRole(u.UserGroup));
        }

        // Helper method to check if a role is already taken in a company
        private async Task<bool> IsRoleAlreadyAssignedInCompanyAsync(string companyCode, string userGroup)
        {
            return await _context.UserAccounts1
                .AnyAsync(u => u.CompanyCode == companyCode && u.UserGroup == userGroup);
        }

        private async Task LoadCompanies()
        {
            try
            {
                var companies = await _context.Companies
                .Where(c => c.Project == true)
                .OrderBy(c => c.CompanyName)
                .Select(c => new
                {
                    c.CompanyCode,
                    DisplayText = $"{c.CompanyCode} - {c.CompanyName}"
                })
                .ToListAsync();

                ViewBag.Companies = companies;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load companies");
                ViewBag.Companies = new List<dynamic>();
            }
        }

        [HttpGet]
        [Authorize]
        public async Task<IActionResult> Profile()
        {
            var userId = int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier));
            var user = await _context.UserAccounts1
                .FirstOrDefaultAsync(u => u.UserId == userId);

            if (user == null)
            {
                return NotFound();
            }

            // Get company name
            var company = await _context.Companies
                .FirstOrDefaultAsync(c => c.CompanyCode == user.CompanyCode);

            var profile = new ProfileVm
            {
                UserId = user.UserId,
                UserName = user.UserName,
                UserLoginId = user.UserLoginId,
                Email = user.Email,
                Phone = user.Phone,
                MemberNo = user.MemberNo,
                Department = user.Department,
                SubCounty = user.SubCounty,
                Ward = user.Ward,
                UserGroup = user.UserGroup,
                Status = user.Status,
                DateCreated = user.DateCreated
            };

            ViewBag.CompanyName = company?.CompanyName ?? "Unknown Company";
            ViewBag.CompanyCode = user.CompanyCode;

            return View(profile);
        }

        // GET: /Account/Logout
        [HttpGet]
        public async Task<IActionResult> Logout()
        {
            try
            {
                var userName = User.Identity?.Name;
                var companyName = User.FindFirstValue("CompanyName");
                var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);

                // ============================================================
                // ✅ UPDATE SESSION LOGOUT TIME
                // ============================================================
                var sessionIdStr = HttpContext.Session.GetString("CurrentSessionId");
                if (!string.IsNullOrEmpty(sessionIdStr) && long.TryParse(sessionIdStr, out long sessionId))
                {
                    await _sessionService.UpdateSessionLogoutAsync(sessionId, "Manual");
                    _logger.LogInformation($"Session {sessionId} logged out for user {userName}");
                }

                await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                HttpContext.Session.Clear();

                _logger.LogInformation($"User {userName} (Company: {companyName}) logged out.");
                return RedirectToAction("Login", "Account");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error during logout");
                await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                HttpContext.Session.Clear();
                return RedirectToAction("Login", "Account");
            }
        }

        // POST: /Account/Logout - For form submissions
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> LogoutPost()
        {
            try
            {
                var userName = User.Identity?.Name;
                var companyName = User.FindFirstValue("CompanyName");
                var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);

                var sessionIdStr = HttpContext.Session.GetString("CurrentSessionId");
                if (!string.IsNullOrEmpty(sessionIdStr) && long.TryParse(sessionIdStr, out long sessionId))
                {
                    await _sessionService.UpdateSessionLogoutAsync(sessionId, "Manual");
                }

                await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                HttpContext.Session.Clear();

                _logger.LogInformation($"User {userName} (Company: {companyName}) logged out.");
                return RedirectToAction("Login", "Account");
            }
            catch
            {
                await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                HttpContext.Session.Clear();
                return RedirectToAction("Login", "Account");
            }
        }


        [HttpGet]
        public IActionResult AccessDenied()
        {
            return View();
        }

        // GET: /Account/CompanySwitch
        [HttpGet]
        [Authorize]
        public async Task<IActionResult> CompanySwitch(string searchTerm = null)
        {
            try
            {
                // ✅ Force refresh claims from database
                var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
                if (!string.IsNullOrEmpty(userId))
                {
                    var user = await _context.UserAccounts1
                        .FirstOrDefaultAsync(u => u.UserId.ToString() == userId);

                    if (user != null)
                    {
                        // Update session with latest company data
                        var company = await _context.Companies
                            .FirstOrDefaultAsync(c => c.CompanyCode == user.CompanyCode);

                        if (company != null)
                        {
                            HttpContext.Session.SetString("CompanyCode", user.CompanyCode);
                            HttpContext.Session.SetString("CompanyName", company.CompanyName ?? "Unknown Company");
                        }
                    }
                }

                var currentUserRole = User.FindFirstValue(ClaimTypes.Role);
                var currentUserGroup = User.FindFirstValue("UserGroup");

                // Allow Super Admin, Admin, and System Administrator
                bool canSwitchCompanies = currentUserRole == "Super Admin" ||
                                          currentUserRole == "Admin" ||
                                          currentUserRole == "System Administrator" ||
                                          currentUserGroup == "Super Admin" ||
                                          currentUserGroup == "Admin" ||
                                          currentUserGroup == "System Administrator";

                if (!canSwitchCompanies)
                {
                    TempData["ErrorMessage"] = "You do not have permission to switch companies. Only Super Admin, Admin, and System Administrator can switch companies.";
                    return RedirectToAction("Index", "Home");
                }

                ViewBag.SearchTerm = searchTerm;

                var companiesQuery = _context.Companies.Where(c => c.Project == true);

                if (!string.IsNullOrEmpty(searchTerm))
                {
                    companiesQuery = companiesQuery.Where(c =>
                        c.CompanyCode.Contains(searchTerm) ||
                        c.CompanyName.Contains(searchTerm));
                }

                var companies = await companiesQuery
                    .OrderBy(c => c.CompanyName)
                    .Select(c => new
                    {
                        c.CompanyCode,
                        c.CompanyName,
                        DisplayText = $"{c.CompanyCode} - {c.CompanyName}"
                    })
                    .ToListAsync();

                ViewBag.Companies = companies;
                ViewBag.TotalCompanies = companies.Count;
                ViewBag.CurrentCompany = User.FindFirstValue("CompanyName") ?? "Unknown";

                return View();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading company switch page");
                TempData["ErrorMessage"] = "Error loading companies list";
                return RedirectToAction("Index", "Home");
            }
        }


        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize]
        public async Task<IActionResult> SwitchCompany(string companyCode)
        {
            try
            {
                var currentUserRole = User.FindFirstValue(ClaimTypes.Role);
                var currentUserGroup = User.FindFirstValue("UserGroup");

                // Allow Super Admin, Admin, and System Administrator
                bool canSwitchCompanies = currentUserRole == "Super Admin" ||
                                          currentUserRole == "Admin" ||
                                          currentUserRole == "System Administrator" ||
                                          currentUserGroup == "Super Admin" ||
                                          currentUserGroup == "Admin" ||
                                          currentUserGroup == "System Administrator";

                if (!canSwitchCompanies)
                {
                    TempData["ErrorMessage"] = "You do not have permission to switch companies.";
                    return RedirectToAction("Index", "Home");
                }

                if (string.IsNullOrEmpty(companyCode))
                {
                    TempData["ErrorMessage"] = "Please select a company to switch to.";
                    return RedirectToAction("CompanySwitch");
                }

                var userId = int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier));
                var user = await _context.UserAccounts1
                    .FirstOrDefaultAsync(u => u.UserId == userId);

                if (user == null)
                {
                    TempData["ErrorMessage"] = "User not found.";
                    return RedirectToAction("CompanySwitch");
                }

                // Validate new company
                var newCompany = await _context.Companies
                    .FirstOrDefaultAsync(c => c.CompanyCode == companyCode && c.Project == true);

                if (newCompany == null)
                {
                    TempData["ErrorMessage"] = $"Company with code {companyCode} not found or inactive.";
                    return RedirectToAction("CompanySwitch");
                }

                // Don't switch to the same company
                if (user.CompanyCode == companyCode)
                {
                    TempData["ErrorMessage"] = $"You are already in company {newCompany.CompanyName}.";
                    return RedirectToAction("CompanySwitch");
                }

                // Update user's company code
                user.CompanyCode = companyCode;
                await _context.SaveChangesAsync();

                // ============================================================
                // ✅ FIX: Rebuild claims with new company data
                // ============================================================

                // Sign out first to clear old claims
                await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);

                // Create new claims with updated company data
                var claims = new List<Claim>
        {
            new Claim(ClaimTypes.NameIdentifier, user.UserId.ToString()),
            new Claim(ClaimTypes.Name, user.UserName),
            new Claim("FullName", user.UserName ?? string.Empty),
            new Claim("Email", user.Email ?? string.Empty),
            new Claim("UserId", user.UserId.ToString()),
            new Claim("CompanyCode", user.CompanyCode ?? "000"),
            new Claim("CompanyName", newCompany.CompanyName ?? "Unknown Company"),
            new Claim("UserLoginId", user.UserLoginId ?? string.Empty)
        };

                if (!string.IsNullOrEmpty(user.UserGroup))
                {
                    claims.Add(new Claim("UserGroup", user.UserGroup));
                    claims.Add(new Claim(ClaimTypes.Role, user.UserGroup));
                }

                if (!string.IsNullOrEmpty(user.Department))
                {
                    claims.Add(new Claim("Department", user.Department));
                }

                if (!string.IsNullOrEmpty(user.MemberNo))
                {
                    claims.Add(new Claim("MemberNo", user.MemberNo));
                }

                if (!string.IsNullOrEmpty(user.Branchcode))
                {
                    claims.Add(new Claim("BranchCode", user.Branchcode));
                }

                var claimsIdentity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
                var authProperties = new AuthenticationProperties
                {
                    IsPersistent = true,
                    ExpiresUtc = DateTimeOffset.UtcNow.AddDays(30)
                };

                // Sign in with new claims
                await HttpContext.SignInAsync(
                    CookieAuthenticationDefaults.AuthenticationScheme,
                    new ClaimsPrincipal(claimsIdentity),
                    authProperties);

                // ============================================================
                // ✅ UPDATE SESSION WITH NEW COMPANY DATA
                // ============================================================

                // Update session variables with new company data
                HttpContext.Session.SetString("CompanyCode", companyCode);
                HttpContext.Session.SetString("CompanyName", newCompany.CompanyName ?? "Unknown Company");

                // Clear any cached data that might be company-specific
                HttpContext.Session.Remove("CurrentSessionId");
                HttpContext.Session.Remove("MemberNo");
                HttpContext.Session.Remove("MemberName");

                // Optional: Create a new session record for the new company
                var sessionIdStr = HttpContext.Session.GetString("CurrentSessionId");
                if (!string.IsNullOrEmpty(sessionIdStr) && long.TryParse(sessionIdStr, out long oldSessionId))
                {
                    // Close old session
                    await _sessionService.UpdateSessionLogoutAsync(oldSessionId, "CompanySwitch");
                }

                // Create new session for new company
                var userSession = await _sessionService.CreateSessionAsync(
                    userId: user.UserId.ToString(),
                    userName: user.UserName,
                    companyCode: companyCode,
                    companyName: newCompany.CompanyName ?? "Unknown Company",
                    userGroup: user.UserGroup ?? "Member"
                );

                if (userSession != null)
                {
                    HttpContext.Session.SetString("CurrentSessionId", userSession.SessionId.ToString());
                }

                _logger.LogInformation($"User {user.UserName} switched from old company to: {newCompany.CompanyName} ({companyCode})");

                // ✅ Return success with redirect to refresh the page
                TempData["SuccessMessage"] = $"Successfully switched to company: {newCompany.CompanyName}";

                // Redirect to refresh the page with new company data
                return RedirectToAction("Index", "Home");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error switching company to {companyCode}");
                TempData["ErrorMessage"] = $"Error switching company: {ex.Message}";
                return RedirectToAction("CompanySwitch");
            }
        }

        private string GenerateUserLoginId(string userName)
        {
            var prefix = userName.Length >= 3
            ? userName.Substring(0, 3).ToUpper()
            : userName.ToUpper();

            var timestamp = DateTime.Now.ToString("yyMMddHHmmss");
            return $"{prefix}{timestamp}";
        }
        private string HashPassword(string password)
        {
            using (var sha256 = SHA256.Create())
            {
                var hashedBytes = sha256.ComputeHash(Encoding.UTF8.GetBytes(password));
                return Convert.ToBase64String(hashedBytes);
            }
        }

        [HttpGet]
        public async Task<IActionResult> GetSubCountiesByCompany(string companyCode)
        {
            try
            {
                // Get company's CIG code or use company code to filter subcounties
                var company = await _context.Companies
                    .FirstOrDefaultAsync(c => c.CompanyCode == companyCode);

                if (company == null)
                {
                    return Json(new List<object>());
                }

                // Get subcounties associated with this company's region
                // You may need to adjust this based on your actual relationship
                var subCounties = await _context.SubCounties
                    .Where(s => s.Status == "Active")
                    .OrderBy(s => s.SubCountyName)
                    .Select(s => new { s.Id, s.SubCountyName, s.SubCountyCode })
                    .ToListAsync();

                return Json(subCounties);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading subcounties");
                return Json(new List<object>());
            }
        }

        [HttpGet]
        public async Task<IActionResult> GetWardsBySubCounty(int subCountyId)
        {
            try
            {
                var wards = await _context.Wards
                    .Where(w => w.SubCountyId == subCountyId && w.Status == "Active")
                    .OrderBy(w => w.WardName)
                    .Select(w => new { w.Id, w.WardName, w.WardCode })
                    .ToListAsync();

                return Json(wards);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading wards");
                return Json(new List<object>());
            }
        }
        // GET: /Account/UserManagement
        [HttpGet]
        [Authorize]
        public async Task<IActionResult> UserManagement(string searchTerm)
        {
            try
            {
                ViewBag.SearchTerm = searchTerm;

                var currentUserRole = User.FindFirstValue(ClaimTypes.Role);
                var currentUserCompanyCode = User.FindFirstValue("CompanyCode");

                List<SACCOBlockChainSystem.Models.DTOs.UserListDTO> users;

                if (currentUserRole == "Super Admin")
                {
                    users = await _userService.GetAllUsersAsync(searchTerm);
                    ViewBag.Companies = await _userService.GetCompaniesForDropdownAsync();
                }
                else
                {
                    users = await _userService.GetUsersByCompanyAsync(currentUserCompanyCode, searchTerm);
                }

                // Convert DTO to ViewModel if needed, or use the same type
                var viewModel = new UserManagementViewModel
                {
                    Users = users.Select(u => new SACCOBlockChainSystem.Models.ViewModels.UserListDTO
                    {
                        UserId = u.UserId,
                        UserName = u.UserName,
                        UserLoginId = u.UserLoginId,
                        Email = u.Email,
                        Phone = u.Phone,
                        Department = u.Department,
                        UserGroup = u.UserGroup,
                        CompanyCode = u.CompanyCode,
                        CompanyName = u.CompanyName,
                        Status = u.Status,
                        IsLocked = u.IsLocked
                    }).ToList(),
                    SearchTerm = searchTerm,
                    IsEditMode = false
                };

                return View(viewModel);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading user management page");
                TempData["ErrorMessage"] = "Error loading users list";
                return View(new UserManagementViewModel { Users = new List<SACCOBlockChainSystem.Models.ViewModels.UserListDTO>() });
            }
        }

        public async Task<IActionResult> Index(string searchTerm)
        {
            try
            {
                ViewBag.SearchTerm = searchTerm;

                // Get current user's company code and role
                var currentUserCompanyCode = User.FindFirstValue("CompanyCode");
                var currentUserRole = User.FindFirstValue(ClaimTypes.Role);

                // Load users with company filtering
                List<SACCOBlockChainSystem.Models.DTOs.UserListDTO> users;

                if (currentUserRole == "Super Admin")
                {
                    // Super Admin can see all users
                    users = await _userService.GetAllUsersAsync(searchTerm);
                }
                else
                {
                    // Regular users only see users from their company
                    users = await _userService.GetUsersByCompanyAsync(currentUserCompanyCode, searchTerm);
                }

                // Load dropdown data for the form (filtered by company for non-super admins)
                ViewBag.UserGroups = await GetVisibleUserGroupsAsync();

                if (currentUserRole == "Super Admin")
                {
                    ViewBag.Companies = await _userService.GetCompaniesForDropdownAsync();
                }
                else
                {
                    // Only show current user's company for non-super admins
                    var company = await _context.Companies
                        .Where(c => c.CompanyCode == currentUserCompanyCode && c.Project == true)
                        .Select(c => new { c.CompanyCode, DisplayText = $"{c.CompanyCode} - {c.CompanyName}" })
                        .FirstOrDefaultAsync();

                    ViewBag.Companies = company != null ? new List<dynamic> { company } : new List<dynamic>();
                }

                // Load subcounties and wards for dropdowns
                ViewBag.SubCounties = await _context.SubCounties
                    .Where(s => s.Status == "Active")
                    .OrderBy(s => s.SubCountyName)
                    .Select(s => new { s.Id, s.SubCountyName })
                    .ToListAsync();

                ViewBag.Wards = await _context.Wards
                    .Where(w => w.Status == "Active")
                    .OrderBy(w => w.WardName)
                    .Select(w => new { w.Id, w.WardName, w.SubCountyId })
                    .ToListAsync();

                // Create the view model with the users list - Convert DTO to ViewModel
                var viewModel = new UserManagementViewModel
                {
                    Users = users.Select(u => new SACCOBlockChainSystem.Models.ViewModels.UserListDTO
                    {
                        UserId = u.UserId,
                        UserName = u.UserName,
                        UserLoginId = u.UserLoginId,
                        Email = u.Email,
                        Phone = u.Phone,
                        Department = u.Department,
                        UserGroup = u.UserGroup,
                        CompanyCode = u.CompanyCode,
                        CompanyName = u.CompanyName,
                        Status = u.Status,
                        IsLocked = u.IsLocked
                    }).ToList(),
                    SearchTerm = searchTerm,
                    IsEditMode = false
                };

                return View(viewModel);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading users list");
                TempData["ErrorMessage"] = "Error loading users list";

                var viewModel = new UserManagementViewModel
                {
                    Users = new List<SACCOBlockChainSystem.Models.ViewModels.UserListDTO>(),
                    SearchTerm = searchTerm,
                    IsEditMode = false
                };

                return View(viewModel);
            }
        }

        // ============================================================
        // GET: /Account/CheckCompanyRoleAvailability
        // Returns which roles are already taken in the given company.
        // Used by the Create User modal to give live feedback BEFORE save.
        // ============================================================
        [HttpGet]
        [Authorize]
        public async Task<IActionResult> CheckCompanyRoleAvailability(string companyCode)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(companyCode))
                {
                    return Json(new
                    {
                        success = false,
                        message = "Company code is required."
                    });
                }

                // Fetch all roles already assigned in this company
                var assignedRoles = await _context.UserAccounts1
                    .Where(u => u.CompanyCode == companyCode && u.UserGroup != null)
                    .Select(u => u.UserGroup)
                    .ToListAsync();

                // Get the full list of selectable roles for the current user
                var visibleRoles = await GetVisibleUserGroupsAsync();

                // Build a lookup: role name -> already taken?
                var takenLookup = assignedRoles
                    .GroupBy(r => r, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);

                // Count system users for the limit check
                var systemUsersCount = await CountSystemUsersByCompanyAsync(companyCode);

                var roles = visibleRoles.Select(r => new
                {
                    role = r,
                    isTaken = takenLookup.ContainsKey(r),
                    isSystemRole = IsSystemUserRole(r)
                }).ToList();

                return Json(new
                {
                    success = true,
                    companyCode = companyCode,
                    systemUsersCount = systemUsersCount,
                    systemUsersLimit = 5,
                    systemUsersFull = systemUsersCount >= 5,
                    roles = roles
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error checking role availability for company {companyCode}");
                return Json(new
                {
                    success = false,
                    message = "Error loading role availability."
                });
            }
        }

        // ============================================================
        // GET: /Account/CheckCompanyRoleAvailabilityForEdit
        // Returns which roles are taken in the given company, EXCLUDING
        // the user being edited (so their own role is not flagged as taken).
        // ============================================================
        [HttpGet]
        [Authorize]
        public async Task<IActionResult> CheckCompanyRoleAvailabilityForEdit(string companyCode, int userId)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(companyCode))
                {
                    return Json(new { success = false, message = "Company code is required." });
                }

                if (userId <= 0)
                {
                    return Json(new { success = false, message = "UserId is required." });
                }

                // Fetch the user being edited (for permission check)
                var editingUser = await _context.UserAccounts1
                    .AsNoTracking()
                    .FirstOrDefaultAsync(u => u.UserId == userId);

                if (editingUser == null)
                {
                    return Json(new { success = false, message = "User not found." });
                }

                // Permission check
                var currentUserRole = User.FindFirstValue(ClaimTypes.Role);
                var currentUserCompanyCode = User.FindFirstValue("CompanyCode");

                if (currentUserRole != "Super Admin" && editingUser.CompanyCode != currentUserCompanyCode)
                {
                    return Json(new { success = false, message = "You don't have permission to check this user." });
                }

                // Fetch roles already assigned in this company, EXCLUDING the current user
                var assignedRoles = await _context.UserAccounts1
                    .Where(u => u.CompanyCode == companyCode
                             && u.UserId != userId
                             && u.UserGroup != null)
                    .Select(u => u.UserGroup)
                    .ToListAsync();

                var visibleRoles = await GetVisibleUserGroupsAsync();

                var takenLookup = assignedRoles
                    .GroupBy(r => r, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);

                // Count system users in this company, excluding the current user
                var allUsersInCompany = await _context.UserAccounts1
                    .Where(u => u.CompanyCode == companyCode && u.UserId != userId)
                    .ToListAsync();

                var systemUsersCount = allUsersInCompany.Count(u => IsSystemUserRole(u.UserGroup));

                // Also report the current user's own role, so we can mark it as "kept"
                var currentUserRoleValue = editingUser.UserGroup ?? string.Empty;

                var roles = visibleRoles.Select(r => new
                {
                    role = r,
                    isTaken = takenLookup.ContainsKey(r),
                    isSystemRole = IsSystemUserRole(r),
                    isCurrentUsersRole = string.Equals(r, currentUserRoleValue, StringComparison.OrdinalIgnoreCase)
                }).ToList();

                return Json(new
                {
                    success = true,
                    companyCode = companyCode,
                    systemUsersCount = systemUsersCount,
                    systemUsersLimit = 5,
                    systemUsersFull = systemUsersCount >= 5,
                    currentUserRole = currentUserRoleValue,
                    roles = roles
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error checking role availability for edit. Company={companyCode}, UserId={userId}");
                return Json(new { success = false, message = "Error loading role availability." });
            }
        }

        // Optional: Add a method to view company user statistics
        [HttpGet]
        [Authorize]
        public async Task<IActionResult> CompanyUserStats(string companyCode)
        {
            if (string.IsNullOrEmpty(companyCode))
            {
                var currentUserCompanyCode = User.FindFirstValue("CompanyCode");
                companyCode = currentUserCompanyCode;
            }

            var allUsers = await _context.UserAccounts1
                .Where(u => u.CompanyCode == companyCode)
                .ToListAsync();

            var systemUsers = allUsers.Where(u => IsSystemUserRole(u.UserGroup)).ToList();
            var roleGroups = allUsers.GroupBy(u => u.UserGroup)
                .Select(g => new { Role = g.Key, Count = g.Count() })
                .ToList();

            var viewModel = new
            {
                CompanyCode = companyCode,
                TotalUsers = allUsers.Count,
                SystemUsersCount = systemUsers.Count,
                SystemUsersLimit = 5,
                SystemUsersRemaining = 5 - systemUsers.Count,
                RoleAssignments = roleGroups,
                HasDuplicateRoles = roleGroups.Any(r => r.Count > 1)
            };

            return Json(viewModel);
        }

        //[HttpPost]
        //[ValidateAntiForgeryToken]
        //public async Task<IActionResult> Create(SignupVm model)
        //{
        //    // Debug: Log what's being received
        //    _logger.LogInformation("=== CREATE USER ATTEMPT ===");
        //    _logger.LogInformation($"Username: {model.UserName}");
        //    _logger.LogInformation($"Email: {model.Email}");
        //    _logger.LogInformation($"CompanyCode: {model.CompanyCode}");
        //    _logger.LogInformation($"SubCountyId: {model.SubCountyId}");
        //    _logger.LogInformation($"WardId: {model.WardId}");
        //    _logger.LogInformation($"ModelState.IsValid: {ModelState.IsValid}");

        //    if (!ModelState.IsValid)
        //    {
        //        _logger.LogWarning("Model validation failed!");
        //        foreach (var key in ModelState.Keys)
        //        {
        //            var errors = ModelState[key].Errors;
        //            if (errors.Any())
        //            {
        //                _logger.LogWarning($"  {key}: {string.Join(", ", errors.Select(e => e.ErrorMessage))}");
        //            }
        //        }

        //        // Reload dropdown data
        //        await LoadCompanies();
        //        ViewBag.UserGroups = await GetVisibleUserGroupsAsync();

        //        TempData["ErrorMessage"] = "Please fix the validation errors.";
        //        return RedirectToAction("Index");
        //    }

        //    // --- Reject attempts to assign Super Admin by anyone who isn't one ---
        //    var currentRole = User.FindFirstValue(ClaimTypes.Role);
        //    var currentGroup = User.FindFirstValue("UserGroup");

        //    bool isSuperAdmin =
        //        currentRole == "Super Admin" || currentGroup == "Super Admin" ||
        //        currentRole == "SuperAdmin" || currentGroup == "SuperAdmin";

        //    if (!isSuperAdmin &&
        //        (string.Equals(model.UserGroup, "Super Admin", StringComparison.OrdinalIgnoreCase) ||
        //         string.Equals(model.UserGroup, "SuperAdmin", StringComparison.OrdinalIgnoreCase)))
        //    {
        //        TempData["ErrorMessage"] = "You are not allowed to assign the Super Admin role.";
        //        return RedirectToAction("Index");
        //    }

        //    try
        //    {
        //        var company = await _context.Companies
        //            .FirstOrDefaultAsync(c => c.CompanyCode == model.CompanyCode && c.Project == true);

        //        if (company == null)
        //        {
        //            TempData["ErrorMessage"] = "Selected company is not available.";
        //            return RedirectToAction("Index");
        //        }

        //        // NEW VALIDATION 1: Check if role already exists in this company
        //        if (await IsRoleAlreadyAssignedInCompanyAsync(model.CompanyCode, model.UserGroup))
        //        {
        //            TempData["ErrorMessage"] = $"The role '{model.UserGroup}' is already assigned to another user in this company. Each role must be unique per company.";
        //            return RedirectToAction("Index");
        //        }

        //        // NEW VALIDATION 2: Check system user limit (max 5)
        //        if (IsSystemUserRole(model.UserGroup))
        //        {
        //            var systemUserCount = await CountSystemUsersByCompanyAsync(model.CompanyCode);
        //            if (systemUserCount >= 5)
        //            {
        //                TempData["ErrorMessage"] = $"Cannot create more than 5 system users (Administrator/System Admin) in this company. Current count: {systemUserCount}/5";
        //                return RedirectToAction("Index");
        //            }
        //        }

        //        // Check for duplicate username
        //        var existingUser = await _context.UserAccounts1
        //            .FirstOrDefaultAsync(u => u.UserName == model.UserName);

        //        if (existingUser != null)
        //        {
        //            TempData["ErrorMessage"] = "Username already exists.";
        //            return RedirectToAction("Index");
        //        }

        //        // Check for duplicate email
        //        if (!string.IsNullOrEmpty(model.Email))
        //        {
        //            var existingEmail = await _context.UserAccounts1
        //                .FirstOrDefaultAsync(u => u.Email == model.Email);

        //            if (existingEmail != null)
        //            {
        //                TempData["ErrorMessage"] = "Email already registered.";
        //                return RedirectToAction("Index");
        //            }
        //        }

        //        // Get SubCounty and Ward names from IDs if selected
        //        string subCountyName = model.SubCounty;
        //        string wardName = model.Ward;

        //        if (model.SubCountyId.HasValue && model.SubCountyId.Value > 0)
        //        {
        //            var subCounty = await _context.SubCounties
        //                .FirstOrDefaultAsync(s => s.Id == model.SubCountyId.Value);
        //            if (subCounty != null)
        //            {
        //                subCountyName = subCounty.SubCountyName;
        //            }
        //        }

        //        if (model.WardId.HasValue && model.WardId.Value > 0)
        //        {
        //            var ward = await _context.Wards
        //                .FirstOrDefaultAsync(w => w.Id == model.WardId.Value);
        //            if (ward != null)
        //            {
        //                wardName = ward.WardName;
        //            }
        //        }

        //        // Create the new user
        //        var user = new UserAccounts1
        //        {
        //            UserName = model.UserName.Trim(),
        //            UserLoginId = GenerateUserLoginId(model.UserName),
        //            Password = HashPassword(model.Password),
        //            Email = model.Email?.Trim(),
        //            Phone = model.Phone?.Trim(),
        //            PhoneNo = model.Phone?.Trim(),
        //            Department = model.Department?.Trim(),
        //            SubCounty = subCountyName,
        //            Ward = wardName,
        //            DateCreated = DateTime.Now,
        //            Status = "Pending", // Set to Active since admin creates
        //            Userstatus = "Pending",
        //            ApprovalStatus = "Pending",
        //            FailedAttempts = 0,
        //            IsLocked = false,
        //            PasswordStatus = "Active",
        //            PassExpire = "No",
        //            UserGroup = string.IsNullOrEmpty(model.UserGroup) ? "Member" : model.UserGroup,
        //            Cigcode = company.Cigcode,
        //            CompanyCode = model.CompanyCode,
        //            Branchcode = company.Cigcode ?? model.CompanyCode,
        //            Superuser = 0,
        //            Authorize = false,
        //            Count = 0
        //        };

        //        // Save to database
        //        _context.UserAccounts1.Add(user);
        //        await _context.SaveChangesAsync();

        //        _logger.LogInformation($"SUCCESS: User '{user.UserName}' created with ID: {user.UserId}");
        //        TempData["SuccessMessage"] = $"User '{user.UserName}' created successfully!";

        //        return RedirectToAction("Index");
        //    }
        //    catch (DbUpdateException dbEx)
        //    {
        //        _logger.LogError(dbEx, "Database error during user creation");
        //        TempData["ErrorMessage"] = "A database error occurred. Please try again.";
        //        return RedirectToAction("Index");
        //    }
        //    catch (Exception ex)
        //    {
        //        _logger.LogError(ex, "Unexpected error during user creation");
        //        TempData["ErrorMessage"] = "An unexpected error occurred. Please try again.";
        //        return RedirectToAction("Index");
        //    }
        //}

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize]
        public async Task<IActionResult> Create(CreateInviteVm model)
        {
            if (!ModelState.IsValid)
            {
                await ReloadCreateDropdownsAsync();
                TempData["ErrorMessage"] = "Please fix the validation errors.";
                return RedirectToAction("Index");
            }

            // Reject anyone assigning Super Admin unless they are one
            var currentRole = User.FindFirstValue(ClaimTypes.Role);
            var currentGroup = User.FindFirstValue("UserGroup");
            bool isSuperAdmin =
                currentRole == "Super Admin" || currentGroup == "Super Admin" ||
                currentRole == "SuperAdmin" || currentGroup == "SuperAdmin";

            if (!isSuperAdmin &&
                (string.Equals(model.UserGroup, "Super Admin", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(model.UserGroup, "SuperAdmin", StringComparison.OrdinalIgnoreCase)))
            {
                TempData["ErrorMessage"] = "You are not allowed to assign the Super Admin role.";
                return RedirectToAction("Index");
            }

            try
            {
                // Company must exist
                var company = await _context.Companies
                    .FirstOrDefaultAsync(c => c.CompanyCode == model.CompanyCode && c.Project == true);
                if (company == null)
                {
                    TempData["ErrorMessage"] = "Selected company is not available.";
                    return RedirectToAction("Index");
                }

                // Role uniqueness within company
                if (await IsRoleAlreadyAssignedInCompanyAsync(model.CompanyCode, model.UserGroup))
                {
                    TempData["ErrorMessage"] =
                        $"The role '{model.UserGroup}' is already assigned in this company.";
                    return RedirectToAction("Index");
                }

                // System-user cap
                if (IsSystemUserRole(model.UserGroup))
                {
                    var count = await CountSystemUsersByCompanyAsync(model.CompanyCode);
                    if (count >= 5)
                    {
                        TempData["ErrorMessage"] =
                            $"Cannot create more than 5 system users in this company. Current: {count}/5";
                        return RedirectToAction("Index");
                    }
                }

                // Email uniqueness (only for non-invited rows)
                if (!string.IsNullOrEmpty(model.Email))
                {
                    var existingEmail = await _context.UserAccounts1
                        .AnyAsync(u => u.Email != null &&
                                       u.Email.ToLower() == model.Email.ToLower() &&
                                       u.Status != "Cancelled");
                    if (existingEmail)
                    {
                        TempData["ErrorMessage"] = "This email is already registered.";
                        return RedirectToAction("Index");
                    }
                }

                // Resolve SubCounty / Ward names
                string? subCountyName = model.SubCounty;
                string? wardName = model.Ward;

                if (model.SubCountyId > 0)
                {
                    var sc = await _context.SubCounties
                        .FirstOrDefaultAsync(s => s.Id == model.SubCountyId);
                    if (sc != null) subCountyName = sc.SubCountyName;
                }
                if (model.WardId > 0)
                {
                    var w = await _context.Wards
                        .FirstOrDefaultAsync(x => x.Id == model.WardId);
                    if (w != null) wardName = w.WardName;
                }

                // Create the pending invite row
                var invite = new UserAccounts1
                {
                    UserName = null,                 // set later by invitee
                    Password = null,                 // set later by invitee
                    UserLoginId = GenerateUserLoginId("INV"), // temporary id
                    Email = model.Email.Trim(),
                    Phone = model.Phone?.Trim(),
                    PhoneNo = model.Phone?.Trim(),
                    Department = model.Department?.Trim(),
                    SubCounty = subCountyName,
                    Ward = wardName,
                    CompanyCode = model.CompanyCode,
                    Cigcode = company.Cigcode,
                    Branchcode = company.Cigcode ?? model.CompanyCode,
                    UserGroup = model.UserGroup,
                    DateCreated = DateTime.Now,
                    Status = "Invited",
                    Userstatus = "Invited",
                    ApprovalStatus = "Pending",   // approval still happens AFTER invitee sets creds
                    FailedAttempts = 0,
                    IsLocked = false,
                    PasswordStatus = "NotSet",
                    PassExpire = "No",
                    Superuser = 0,
                    Authorize = false,
                    Count = 0,

                    InviteToken = Guid.NewGuid().ToString("N"),
                    InviteTokenExpiresAt = DateTime.UtcNow.AddHours(24),
                    InviteAcceptedAt = null
                };

                _context.UserAccounts1.Add(invite);
                await _context.SaveChangesAsync();

                // Build the invite link
                var inviteUrl = Url.Action(
                    "AcceptInvite", "Account",
                    new { token = invite.InviteToken },
                    protocol: Request.Scheme)!;

                // Send the email
                var emailService = HttpContext.RequestServices.GetService<IEmailService>();
                bool sent = false;
                if (emailService != null)
                {
                    sent = await emailService.SendUserInviteAsync(
                        invite.Email,
                        company.CompanyName,
                        invite.UserGroup,
                        inviteUrl,
                        invite.InviteTokenExpiresAt!.Value);
                }

                if (sent)
                {
                    TempData["SuccessMessage"] =
                        $"Invitation sent to {invite.Email}. They have 24 hours to complete setup.";
                }
                else
                {
                    TempData["ErrorMessage"] =
                        "Invite created but the email could not be sent. " +
                        $"You can resend it from the Users list. Invite token: {invite.InviteToken}";
                }

                return RedirectToAction("Index");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error creating user invite");
                TempData["ErrorMessage"] = "An unexpected error occurred while sending the invite.";
                return RedirectToAction("Index");
            }
        }

        private async Task ReloadCreateDropdownsAsync()
        {
            await LoadCompanies();
            ViewBag.UserGroups = await GetVisibleUserGroupsAsync();
            ViewBag.SubCounties = await _context.SubCounties
                .Where(s => s.Status == "Active")
                .OrderBy(s => s.SubCountyName)
                .Select(s => new { s.Id, s.SubCountyName })
                .ToListAsync();
        }


        // GET: /Account/AcceptInvite?token=...
        [HttpGet]
        [AllowAnonymous]
        public async Task<IActionResult> AcceptInvite(string token)
        {
            if (string.IsNullOrWhiteSpace(token))
            {
                TempData["ErrorMessage"] = "Invitation token is missing.";
                return RedirectToAction("Login");
            }

            var invite = await _context.UserAccounts1
                .FirstOrDefaultAsync(u => u.InviteToken == token);

            if (invite == null)
            {
                TempData["ErrorMessage"] = "This invitation link is invalid.";
                return RedirectToAction("Login");
            }

            if (invite.InviteAcceptedAt != null)
            {
                TempData["ErrorMessage"] = "This invitation has already been accepted. Please log in.";
                return RedirectToAction("Login");
            }

            if (invite.InviteTokenExpiresAt.HasValue &&
                invite.InviteTokenExpiresAt.Value < DateTime.UtcNow)
            {
                TempData["ErrorMessage"] =
                    "This invitation has expired. Please ask your administrator to resend it.";
                return RedirectToAction("Login");
            }

            var companyName = await _context.Companies
                .Where(c => c.CompanyCode == invite.CompanyCode)
                .Select(c => c.CompanyName)
                .FirstOrDefaultAsync();

            var model = new AcceptInviteVm
            {
                Token = token,
                Email = invite.Email,
                CompanyName = companyName,
                UserGroup = invite.UserGroup
            };

            return View(model);
        }


        // POST: /Account/AcceptInvite
        [HttpPost]
        [ValidateAntiForgeryToken]
        [AllowAnonymous]
        public async Task<IActionResult> AcceptInvite(AcceptInviteVm model)
        {
            // ---- Enforce the three mandatory uploads (server-side, no content checks) ----
            if (model.PassportPhoto == null || model.PassportPhoto.Length == 0)
            {
                ModelState.AddModelError(nameof(model.PassportPhoto), "Passport photo is required.");
            }

            if (model.IdFront == null || model.IdFront.Length == 0)
            {
                ModelState.AddModelError(nameof(model.IdFront), "ID front image is required.");
            }

            if (model.IdBack == null || model.IdBack.Length == 0)
            {
                ModelState.AddModelError(nameof(model.IdBack), "ID back image is required.");
            }

            if (!ModelState.IsValid)
            {
                // Re-hydrate display-only fields so the view doesn't lose context
                var companyName = await _context.Companies
                    .Where(c => c.CompanyCode == (model.Token != null
                        ? _context.UserAccounts1
                            .Where(u => u.InviteToken == model.Token)
                            .Select(u => u.CompanyCode)
                            .FirstOrDefault()
                        : null))
                    .Select(c => c.CompanyName)
                    .FirstOrDefaultAsync();

                model.CompanyName = companyName;
                return View(model);
            }

            var invite = await _context.UserAccounts1
                .FirstOrDefaultAsync(u => u.InviteToken == model.Token);

            if (invite == null)
            {
                TempData["ErrorMessage"] = "This invitation link is invalid.";
                return RedirectToAction("Login");
            }

            if (invite.InviteAcceptedAt != null)
            {
                TempData["ErrorMessage"] = "This invitation has already been accepted.";
                return RedirectToAction("Login");
            }

            if (invite.InviteTokenExpiresAt.HasValue &&
                invite.InviteTokenExpiresAt.Value < DateTime.UtcNow)
            {
                TempData["ErrorMessage"] =
                    "This invitation has expired. Please ask your administrator to resend it.";
                return RedirectToAction("Login");
            }

            // Username uniqueness (case-insensitive)
            var uname = model.UserName.Trim();
            var taken = await _context.UserAccounts1
                .AnyAsync(u => u.UserId != invite.UserId &&
                               u.UserName != null &&
                               u.UserName.ToLower() == uname.ToLower());

            if (taken)
            {
                ModelState.AddModelError("UserName", "That username is already taken.");
                return View(model);
            }

            // ============================================================
            // Save the three uploaded documents (no content verification)
            // ============================================================
            try
            {
                var uploadsRoot = Path.Combine(
                    Directory.GetCurrentDirectory(), "wwwroot", "uploads", "users", invite.UserId.ToString());

                Directory.CreateDirectory(uploadsRoot);

                // Passport photo
                var passportExt = Path.GetExtension(model.PassportPhoto!.FileName);
                var passportName = $"passport_{Guid.NewGuid():N}{passportExt}";
                var passportFull = Path.Combine(uploadsRoot, passportName);
                using (var fs = new FileStream(passportFull, FileMode.Create))
                {
                    await model.PassportPhoto.CopyToAsync(fs);
                }
                model.PassportPhotoPath = $"/uploads/users/{invite.UserId}/{passportName}";

                // ID front
                var idFrontExt = Path.GetExtension(model.IdFront!.FileName);
                var idFrontName = $"idfront_{Guid.NewGuid():N}{idFrontExt}";
                var idFrontFull = Path.Combine(uploadsRoot, idFrontName);
                using (var fs = new FileStream(idFrontFull, FileMode.Create))
                {
                    await model.IdFront.CopyToAsync(fs);
                }
                model.IdFrontPath = $"/uploads/users/{invite.UserId}/{idFrontName}";

                // ID back
                var idBackExt = Path.GetExtension(model.IdBack!.FileName);
                var idBackName = $"idback_{Guid.NewGuid():N}{idBackExt}";
                var idBackFull = Path.Combine(uploadsRoot, idBackName);
                using (var fs = new FileStream(idBackFull, FileMode.Create))
                {
                    await model.IdBack.CopyToAsync(fs);
                }
                model.IdBackPath = $"/uploads/users/{invite.UserId}/{idBackName}";
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to save uploaded documents for invite {Token}", model.Token);
                ModelState.AddModelError(string.Empty, "Could not save uploaded documents. Please try again.");
                return View(model);
            }

            // ============================================================
            // Apply the invitee's credentials + document paths
            // ============================================================
            invite.UserName = uname;
            invite.Password = HashPassword(model.Password);
            invite.UserLoginId = GenerateUserLoginId(uname);
            invite.InviteAcceptedAt = DateTime.UtcNow;
            invite.InviteToken = null;
            invite.InviteTokenExpiresAt = null;
            invite.PasswordStatus = "Active";

            // NEW: persist the three document paths
            invite.PassportPhotoPath = model.PassportPhotoPath;
            invite.IdFrontPath = model.IdFrontPath;
            invite.IdBackPath = model.IdBackPath;

            // Pending admin approval — cannot log in yet
            invite.Status = "Pending";
            invite.Userstatus = "Pending";
            invite.ApprovalStatus = "Pending";
            invite.RequireOtp = true;

            // >>> To auto-approve on accept (skip admin review), use instead:
            // invite.Status         = "Active";
            // invite.Userstatus     = "Active";
            // invite.ApprovalStatus = "Approved";

            await _context.SaveChangesAsync();

            _logger.LogInformation(
                "User {UserName} ({Email}) accepted invite for company {CompanyCode} — awaiting admin approval. " +
                "Documents: Passport={Passport}, IdFront={IdFront}, IdBack={IdBack}",
                invite.UserName, invite.Email, invite.CompanyCode,
                invite.PassportPhotoPath, invite.IdFrontPath, invite.IdBackPath);

            // ============================================================
            // If someone is logged in (e.g. an admin testing the invite),
            // sign them out so the redirect lands on an anonymous login page.
            // ============================================================
            if (User.Identity?.IsAuthenticated == true)
            {
                try
                {
                    var sessionIdStr = HttpContext.Session.GetString("CurrentSessionId");
                    if (!string.IsNullOrEmpty(sessionIdStr) && long.TryParse(sessionIdStr, out long sessionId))
                    {
                        await _sessionService.UpdateSessionLogoutAsync(sessionId, "InviteAccepted");
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex,
                        "Failed to close session for {User} after invite acceptance",
                        User.Identity?.Name);
                }

                await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                HttpContext.Session.Clear();
            }

            TempData["SuccessMessage"] =
                $"✅ Your account has been set up successfully! " +
                $"Your registration is now pending admin approval. " +
                $"You will be notified once your account is activated — then you can log in with " +
                $"username '{uname}'.";

            return RedirectToAction("Login");
        }


        //[HttpPost]
        //[ValidateAntiForgeryToken]
        //[AllowAnonymous]
        //public async Task<IActionResult> AcceptInvite(AcceptInviteVm model)
        //{
        //    // ---- 1. Mandatory File Checks ----
        //    if (model.PassportPhoto == null || model.PassportPhoto.Length == 0)
        //        ModelState.AddModelError(nameof(model.PassportPhoto), "Passport photo is required.");
        //    if (model.IdFront == null || model.IdFront.Length == 0)
        //        ModelState.AddModelError(nameof(model.IdFront), "ID front image is required.");
        //    if (model.IdBack == null || model.IdBack.Length == 0)
        //        ModelState.AddModelError(nameof(model.IdBack), "ID back image is required.");

        //    if (!ModelState.IsValid)
        //    {
        //        var companyName = await _context.Companies
        //            .Where(c => c.CompanyCode == (model.Token != null
        //                ? _context.UserAccounts1.Where(u => u.InviteToken == model.Token).Select(u => u.CompanyCode).FirstOrDefault()
        //                : null))
        //            .Select(c => c.CompanyName).FirstOrDefaultAsync();
        //        model.CompanyName = companyName;
        //        return View(model);
        //    }

        //    var invite = await _context.UserAccounts1.FirstOrDefaultAsync(u => u.InviteToken == model.Token);
        //    if (invite == null) { TempData["ErrorMessage"] = "Invalid link."; return RedirectToAction("Login"); }
        //    if (invite.InviteAcceptedAt != null) { TempData["ErrorMessage"] = "Already accepted."; return RedirectToAction("Login"); }
        //    if (invite.InviteTokenExpiresAt.HasValue && invite.InviteTokenExpiresAt.Value < DateTime.UtcNow)
        //    { TempData["ErrorMessage"] = "Invitation expired."; return RedirectToAction("Login"); }

        //    var uname = model.UserName.Trim();
        //    var taken = await _context.UserAccounts1.AnyAsync(u => u.UserId != invite.UserId && u.UserName != null && u.UserName.ToLower() == uname.ToLower());
        //    if (taken) { ModelState.AddModelError("UserName", "Username taken."); return View(model); }

        //    try
        //    {
        //        // ---- 2. Save Files Temporarily ----
        //        var uploadsRoot = Path.Combine(Directory.GetCurrentDirectory(), "wwwroot", "uploads", "users", invite.UserId.ToString());
        //        Directory.CreateDirectory(uploadsRoot);

        //        var passportExt = Path.GetExtension(model.PassportPhoto!.FileName);
        //        var passportName = $"passport_{Guid.NewGuid():N}{passportExt}";
        //        var passportFull = Path.Combine(uploadsRoot, passportName);
        //        using (var fs = new FileStream(passportFull, FileMode.Create)) { await model.PassportPhoto.CopyToAsync(fs); }

        //        var idFrontExt = Path.GetExtension(model.IdFront!.FileName);
        //        var idFrontName = $"idfront_{Guid.NewGuid():N}{idFrontExt}";
        //        var idFrontFull = Path.Combine(uploadsRoot, idFrontName);
        //        using (var fs = new FileStream(idFrontFull, FileMode.Create)) { await model.IdFront.CopyToAsync(fs); }

        //        var idBackExt = Path.GetExtension(model.IdBack!.FileName);
        //        var idBackName = $"idback_{Guid.NewGuid():N}{idBackExt}";
        //        var idBackFull = Path.Combine(uploadsRoot, idBackName);
        //        using (var fs = new FileStream(idBackFull, FileMode.Create)) { await model.IdBack.CopyToAsync(fs); }

        //        // ---- 3. Call Smile ID SYNCHRONOUSLY ----
        //        string passportBase64 = Convert.ToBase64String(await System.IO.File.ReadAllBytesAsync(passportFull));
        //        string idFrontBase64 = Convert.ToBase64String(await System.IO.File.ReadAllBytesAsync(idFrontFull));
        //        string idBackBase64 = Convert.ToBase64String(await System.IO.File.ReadAllBytesAsync(idBackFull));

        //        // 🚨 GENERATE THE SIGNATURE
        //        string apiKey = _configuration["SmileId:ApiKey"];
        //        string partnerId = _configuration["SmileId:PartnerId"];

        //        string timeStamp = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fffZ", System.Globalization.CultureInfo.InvariantCulture);
        //        string dataToHash = timeStamp + partnerId + "sid_request";

        //        string signature;
        //        using (var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(apiKey)))
        //        {
        //            var hashBytes = hmac.ComputeHash(Encoding.UTF8.GetBytes(dataToHash));
        //            signature = Convert.ToBase64String(hashBytes);
        //        }

        //        // 🚨 DECLARE smileRequest HERE (Outside the using block)
        //        var smileRequest = new
        //        {
        //            partner_id = partnerId,
        //            partner_params = new
        //            {
        //                job_id = Guid.NewGuid().ToString(), // Unique ID for this specific job
        //                user_id = invite.UserId.ToString(), // Unique ID for the user
        //                job_type = 6 // 6 is for Document Verification [citation:27]
        //            },
        //            partner_job_id = invite.UserId.ToString(),
        //            country = "KE",
        //            id_type = "NATIONAL_ID",
        //            id_number = "12345678", // Sandbox test ID. In production, you must pass the actual ID number.
        //            id_image_front = idFrontBase64,
        //            id_image_back = idBackBase64,
        //            selfie_image = passportBase64,
        //            signature = signature,  // REQUIRED for v1
        //            timestamp = timeStamp   // REQUIRED for v1
        //        };

        //        // 🚨 USE A SINGLE CLIENT (No Bearer token for v1 signature auth)
        //        var client = _httpClientFactory.CreateClient();

        //        var jsonContent = new StringContent(JsonSerializer.Serialize(smileRequest), Encoding.UTF8, "application/json");
        //        var response = await client.PostAsync($"{_configuration["SmileId:BaseUrl"]}/id_verification", jsonContent);
        //        var responseString = await response.Content.ReadAsStringAsync();

        //        if (!response.IsSuccessStatusCode)
        //        {
        //            _logger.LogError($"Smile ID API Error: {responseString}");
        //            ModelState.AddModelError(string.Empty, "ID Verification service is currently unavailable. Please try again later.");

        //            // Cleanup files if API fails
        //            System.IO.File.Delete(passportFull);
        //            System.IO.File.Delete(idFrontFull);
        //            System.IO.File.Delete(idBackFull);

        //            return View(model);
        //        }

        //        // ---- 4. Parse the Result ----
        //        using var doc = JsonDocument.Parse(responseString);
        //        var root = doc.RootElement;

        //        // Smile ID returns a "ResultCode" in the JSON response
        //        string resultCode = root.TryGetProperty("ResultCode", out var rc) ? rc.GetString() : "";

        //        // 0810 means Approved/Cleared. 0811 means Rejected.
        //        if (resultCode == "0810" || resultCode == "APPROVED")
        //        {
        //            // ✅ SUCCESS: Activate User
        //            invite.UserName = uname;
        //            invite.Password = HashPassword(model.Password);
        //            invite.UserLoginId = GenerateUserLoginId(uname);
        //            invite.InviteAcceptedAt = DateTime.UtcNow;
        //            invite.InviteToken = null;
        //            invite.InviteTokenExpiresAt = null;
        //            invite.PasswordStatus = "Active";

        //            invite.PassportPhotoPath = $"/uploads/users/{invite.UserId}/{passportName}";
        //            invite.IdFrontPath = $"/uploads/users/{invite.UserId}/{idFrontName}";
        //            invite.IdBackPath = $"/uploads/users/{invite.UserId}/{idBackName}";

        //            invite.Status = "Active";
        //            invite.Userstatus = "Active";
        //            invite.ApprovalStatus = "Approved";
        //            invite.IdVerification = "Approved";

        //            await _context.SaveChangesAsync();

        //            TempData["SuccessMessage"] = "✅ ID Verified Successfully! Your account is now active. You can log in.";
        //            return RedirectToAction("Login");
        //        }
        //        else
        //        {
        //            // ❌ FAILED: Reject User & Delete Files
        //            _logger.LogWarning($"ID Verification Failed for {uname}. Code: {resultCode}");

        //            System.IO.File.Delete(passportFull);
        //            System.IO.File.Delete(idFrontFull);
        //            System.IO.File.Delete(idBackFull);

        //            ModelState.AddModelError(string.Empty, "The uploaded ID could not be verified. Please ensure the images are clear, well-lit, and valid.");
        //            return View(model);
        //        }
        //    }
        //    catch (Exception ex)
        //    {
        //        _logger.LogError(ex, "Failed to process documents.");
        //        ModelState.AddModelError(string.Empty, "An error occurred during verification. Please try again.");
        //        return View(model);
        //    }
        //}


        public string GenerateSmileIdSignature(string apiKey, string partnerId)
        {
            // 1. Generate a UTC timestamp in the exact format Smile ID expects
            string timeStamp = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fffZ", System.Globalization.CultureInfo.InvariantCulture);

            // 2. Concatenate the timestamp, partner ID, and "sid_request"
            string data = timeStamp + partnerId + "sid_request";

            // 3. Create the HMAC-SHA256 hash using your API Key
            UTF8Encoding utf8 = new UTF8Encoding();
            byte[] key = utf8.GetBytes(apiKey);
            byte[] message = utf8.GetBytes(data);

            using (HMACSHA256 hash = new HMACSHA256(key))
            {
                byte[] signatureBytes = hash.ComputeHash(message);
                string signature = Convert.ToBase64String(signatureBytes);

                // Return both the signature and the timestamp you used
                return $"{signature}|{timeStamp}";
            }
        }


        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize]
        public async Task<IActionResult> ResendInvite(int userId)
        {
            var user = await _context.UserAccounts1.FindAsync(userId);
            if (user == null)
                return Json(new { success = false, message = "User not found." });

            if (user.Status != "Invited" || user.InviteAcceptedAt != null)
                return Json(new { success = false, message = "This user is not pending an invite." });

            user.InviteToken = Guid.NewGuid().ToString("N");
            user.InviteTokenExpiresAt = DateTime.UtcNow.AddHours(24);
            await _context.SaveChangesAsync();

            var companyName = await _context.Companies
                .Where(c => c.CompanyCode == user.CompanyCode)
                .Select(c => c.CompanyName)
                .FirstOrDefaultAsync() ?? "EasySacco";

            var inviteUrl = Url.Action("AcceptInvite", "Account",
                new { token = user.InviteToken }, protocol: Request.Scheme)!;

            var email = HttpContext.RequestServices.GetRequiredService<IEmailService>();
            var ok = await email.SendUserInviteAsync(
                user.Email!, companyName, user.UserGroup!, inviteUrl,
                user.InviteTokenExpiresAt.Value);

            return Json(new { success = ok, message = ok ? "Invitation resent." : "Failed to send email." });
        }






       

        // GET: /Account/Edit/5
        [HttpGet]
        [Authorize]
        public async Task<IActionResult> Edit(int id)
        {
            try
            {
                var user = await _context.UserAccounts1
                    .FirstOrDefaultAsync(u => u.UserId == id);

                if (user == null)
                {
                    TempData["ErrorMessage"] = "User not found.";
                    return RedirectToAction("Index");
                }

                // Check permissions - only Super Admin or users from same company can edit
                var currentUserRole = User.FindFirstValue(ClaimTypes.Role);
                var currentUserCompanyCode = User.FindFirstValue("CompanyCode");

                if (currentUserRole != "Super Admin" && user.CompanyCode != currentUserCompanyCode)
                {
                    TempData["ErrorMessage"] = "You don't have permission to edit this user.";
                    return RedirectToAction("Index");
                }

                // Load dropdown data
                await LoadCompanies();
                ViewBag.UserGroups = await GetVisibleUserGroupsAsync();

                // ===== FIX: Load SubCounties for dropdown =====
                ViewBag.SubCounties = await _context.SubCounties
                    .Where(s => s.Status == "Active")
                    .OrderBy(s => s.SubCountyName)
                    .Select(s => new { s.Id, s.SubCountyName })
                    .ToListAsync();

                // Get SubCounty and Ward IDs for dropdown selection
                int? subCountyId = null;
                int? wardId = null;

                if (!string.IsNullOrEmpty(user.SubCounty))
                {
                    var subCounty = await _context.SubCounties
                        .FirstOrDefaultAsync(s => s.SubCountyName == user.SubCounty);
                    if (subCounty != null)
                    {
                        subCountyId = subCounty.Id;
                    }
                }

                if (!string.IsNullOrEmpty(user.Ward))
                {
                    var ward = await _context.Wards
                        .FirstOrDefaultAsync(w => w.WardName == user.Ward);
                    if (ward != null)
                    {
                        wardId = ward.Id;
                    }
                }

                // Create the EditUserVm
                var model = new EditUserVm
                {
                    UserId = user.UserId,
                    UserName = user.UserName,
                    UserLoginId = user.UserLoginId,
                    Email = user.Email,
                    Phone = user.Phone,
                    Department = user.Department,
                    SubCounty = user.SubCounty,
                    Ward = user.Ward,
                    SubCountyId = subCountyId,
                    WardId = wardId,
                    UserGroup = user.UserGroup,
                    CompanyCode = user.CompanyCode,
                    Status = user.Status,
                    IsLocked = user.IsLocked ?? false,
                    DateCreated = user.DateCreated,
                    AvailableStatuses = new List<string> { "Active", "Inactive", "Pending", "Locked" }
                };

                return View(model);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error in Edit GET for userId {id}");
                TempData["ErrorMessage"] = "An error occurred while loading the user data.";
                return RedirectToAction("Index");
            }
        }

        // POST: /Account/Edit/5
        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize]
        public async Task<IActionResult> Edit(int id, EditUserVm model)
        {
            if (id != model.UserId)
            {
                TempData["ErrorMessage"] = "User ID mismatch.";
                return RedirectToAction("Index");
            }

            if (!ModelState.IsValid)
            {
                // Reload dropdown data
                await LoadCompanies();
                ViewBag.UserGroups = await GetVisibleUserGroupsAsync();

                // ===== FIX: Reload SubCounties when validation fails =====
                ViewBag.SubCounties = await _context.SubCounties
                    .Where(s => s.Status == "Active")
                    .OrderBy(s => s.SubCountyName)
                    .Select(s => new { s.Id, s.SubCountyName })
                    .ToListAsync();

                return View(model);
            }

            // --- Reject attempts to assign Super Admin by anyone who isn't one ---
            var currentRole = User.FindFirstValue(ClaimTypes.Role);
            var currentGroup = User.FindFirstValue("UserGroup");

            bool isSuperAdmin =
                currentRole == "Super Admin" || currentGroup == "Super Admin" ||
                currentRole == "SuperAdmin" || currentGroup == "SuperAdmin";

            if (!isSuperAdmin &&
                (string.Equals(model.UserGroup, "Super Admin", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(model.UserGroup, "SuperAdmin", StringComparison.OrdinalIgnoreCase)))
            {
                TempData["ErrorMessage"] = "You are not allowed to assign the Super Admin role.";
                return RedirectToAction("Index");
            }

            try
            {
                var user = await _context.UserAccounts1
                    .FirstOrDefaultAsync(u => u.UserId == id);

                if (user == null)
                {
                    TempData["ErrorMessage"] = "User not found.";
                    return RedirectToAction("Index");
                }

                // Check if role is being changed
                bool isRoleChanging = user.UserGroup != model.UserGroup;

                if (isRoleChanging)
                {
                    // VALIDATION 1: New role must not already exist in same company (excluding current user)
                    var roleExists = await _context.UserAccounts1
                        .AnyAsync(u => u.CompanyCode == user.CompanyCode &&
                                      u.UserGroup == model.UserGroup &&
                                      u.UserId != id);

                    if (roleExists)
                    {
                        TempData["ErrorMessage"] = $"The role '{model.UserGroup}' is already assigned to another user in this company. Each role must be unique per company.";
                        return RedirectToAction("Index");
                    }

                    // VALIDATION 2: Check system user limit if new role is system role
                    if (IsSystemUserRole(model.UserGroup) && !IsSystemUserRole(user.UserGroup))
                    {
                        var systemUserCount = await CountSystemUsersByCompanyAsync(user.CompanyCode);
                        if (systemUserCount >= 5)
                        {
                            TempData["ErrorMessage"] = $"Cannot add more system users. This company already has {systemUserCount}/5 system users.";
                            return RedirectToAction("Index");
                        }
                    }
                }

                // Check permissions
                var currentUserRole = User.FindFirstValue(ClaimTypes.Role);
                var currentUserCompanyCode = User.FindFirstValue("CompanyCode");

                if (currentUserRole != "Super Admin" && user.CompanyCode != currentUserCompanyCode)
                {
                    TempData["ErrorMessage"] = "You don't have permission to edit this user.";
                    return RedirectToAction("Index");
                }

                // Get SubCounty and Ward names from IDs if selected
                string subCountyName = model.SubCounty;
                string wardName = model.Ward;

                if (model.SubCountyId.HasValue && model.SubCountyId.Value > 0)
                {
                    var subCounty = await _context.SubCounties
                        .FirstOrDefaultAsync(s => s.Id == model.SubCountyId.Value);
                    if (subCounty != null)
                    {
                        subCountyName = subCounty.SubCountyName;
                    }
                }

                if (model.WardId.HasValue && model.WardId.Value > 0)
                {
                    var ward = await _context.Wards
                        .FirstOrDefaultAsync(w => w.Id == model.WardId.Value);
                    if (ward != null)
                    {
                        wardName = ward.WardName;
                    }
                }

                // Update user properties
                user.UserName = model.UserName?.Trim();
                user.Email = model.Email?.Trim();
                user.Phone = model.Phone?.Trim();
                user.PhoneNo = model.Phone?.Trim();
                user.Department = model.Department?.Trim();
                user.SubCounty = subCountyName;
                user.Ward = wardName;
                user.UserGroup = model.UserGroup;
                user.CompanyCode = model.CompanyCode;
                user.Status = model.Status;

                // If status is changed to Active, also update Userstatus
                if (model.Status == "Active")
                {
                    user.Userstatus = "Active";
                    if (model.Status == "Active" && user.IsLocked == true)
                    {
                        user.IsLocked = false;
                        user.FailedAttempts = 0;
                    }
                }
                else if (model.Status == "Locked")
                {
                    user.IsLocked = true;
                    user.Userstatus = "Locked";
                }
                else if (model.Status == "Pending")
                {
                    user.Userstatus = "Pending";
                    user.ApprovalStatus = "Pending";
                }

                await _context.SaveChangesAsync();

                _logger.LogInformation($"User {user.UserName} (ID: {user.UserId}) updated successfully by {User.Identity?.Name}");
                TempData["SuccessMessage"] = $"User '{user.UserName}' updated successfully.";

                return RedirectToAction("Index");
            }
            catch (DbUpdateException dbEx)
            {
                _logger.LogError(dbEx, $"Database error in Edit POST for userId {id}");
                ModelState.AddModelError(string.Empty, "A database error occurred while updating the user.");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error in Edit POST for userId {id}");
                ModelState.AddModelError(string.Empty, "An unexpected error occurred while updating the user.");
            }

            // Reload dropdown data if there was an error
            await LoadCompanies();
            ViewBag.UserGroups = await GetVisibleUserGroupsAsync();

            // ===== FIX: Reload SubCounties when there's an error =====
            ViewBag.SubCounties = await _context.SubCounties
                .Where(s => s.Status == "Active")
                .OrderBy(s => s.SubCountyName)
                .Select(s => new { s.Id, s.SubCountyName })
                .ToListAsync();

            return View(model);
        }

        // GET: /Account/Details/5
        [HttpGet]
        [Authorize]
        public async Task<IActionResult> Details(int id)
        {
            try
            {
                var user = await _context.UserAccounts1
                    .FirstOrDefaultAsync(u => u.UserId == id);

                if (user == null)
                {
                    TempData["ErrorMessage"] = "User not found.";
                    return RedirectToAction("Index");
                }

                // Check permissions
                var currentUserRole = User.FindFirstValue(ClaimTypes.Role);
                var currentUserCompanyCode = User.FindFirstValue("CompanyCode");

                if (currentUserRole != "Super Admin" && user.CompanyCode != currentUserCompanyCode)
                {
                    TempData["ErrorMessage"] = "You don't have permission to view this user.";
                    return RedirectToAction("Index");
                }

                var company = await _context.Companies
                    .FirstOrDefaultAsync(c => c.CompanyCode == user.CompanyCode);

                var model = new UserDetailsVm
                {
                    UserId = user.UserId,
                    UserName = user.UserName,
                    UserLoginId = user.UserLoginId,
                    Email = user.Email,
                    Phone = user.Phone,
                    Department = user.Department,
                    SubCounty = user.SubCounty,
                    Ward = user.Ward,
                    UserGroup = user.UserGroup,
                    CompanyCode = user.CompanyCode,
                    CompanyName = company?.CompanyName ?? "Unknown",
                    Status = user.Status,
                    Userstatus = user.Userstatus,
                    ApprovalStatus = user.ApprovalStatus,
                    IsLocked = user.IsLocked ?? false,
                    FailedAttempts = user.FailedAttempts ?? 0,
                    DateCreated = user.DateCreated,
                    PasswordStatus = user.PasswordStatus,
                    PassExpire = user.PassExpire,

                    // NEW: Map the document paths
                    PassportPhotoPath = user.PassportPhotoPath,
                    IdFrontPath = user.IdFrontPath,
                    IdBackPath = user.IdBackPath
                };

                return View(model);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error in Details for userId {id}");
                TempData["ErrorMessage"] = "An error occurred while loading user details.";
                return RedirectToAction("Index");
            }
        }

        // ============================================================
        // Role catalog, filtered by who the current user is:
        //   - Super Admin sees every role including "Super Admin"
        //   - Everyone else sees every role EXCEPT "Super Admin"
        // ============================================================
        private async Task<List<string>> GetVisibleUserGroupsAsync()
        {
            var currentRole = User.FindFirstValue(ClaimTypes.Role);
            var currentGroup = User.FindFirstValue("UserGroup");

            bool isSuperAdmin =
                currentRole == "Super Admin" || currentGroup == "Super Admin" ||
                currentRole == "SuperAdmin" || currentGroup == "SuperAdmin";

            var all = await _userService.GetUserGroupsAsync();

            if (isSuperAdmin)
                return all;

            // Remove protected roles from the list for non-Super-Admins
            var blocked = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "Super Admin",
                "SuperAdmin"
            };

            return all.Where(g => !blocked.Contains(g)).ToList();
        }

        // POST: /Account/LockUser
        [HttpPost]
        [Authorize]
        public async Task<IActionResult> LockUser(int userId)
        {
            try
            {
                var user = await _context.UserAccounts1
                    .FirstOrDefaultAsync(u => u.UserId == userId);

                if (user == null)
                {
                    return Json(new { success = false, message = "User not found" });
                }

                // Check permissions
                var currentUserRole = User.FindFirstValue(ClaimTypes.Role);
                var currentUserCompanyCode = User.FindFirstValue("CompanyCode");

                if (currentUserRole != "Super Admin" && user.CompanyCode != currentUserCompanyCode)
                {
                    return Json(new { success = false, message = "You don't have permission to lock this user" });
                }

                user.IsLocked = true;
                user.Status = "Locked";
                user.Userstatus = "Locked";
                await _context.SaveChangesAsync();

                _logger.LogInformation($"User {user.UserName} locked by {User.Identity?.Name}");
                return Json(new { success = true, message = "User locked successfully" });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error locking user {userId}");
                return Json(new { success = false, message = "An error occurred" });
            }
        }


        [HttpGet]
        public IActionResult ForgotPassword()
        {
            if (User.Identity.IsAuthenticated)
            {
                return RedirectToAction("Index", "Home");
            }
            return View();
        }

        // POST: /Account/ForgotPassword
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ForgotPassword(ForgotPasswordVm model)
        {
            if (!ModelState.IsValid)
            {
                return View(model);
            }

            try
            {
                // ============================================================
                // Look up user by EMAIL (case-insensitive)
                // ============================================================
                var email = model.Email.Trim();
                var user = await _context.UserAccounts1
                    .FirstOrDefaultAsync(u => u.Email != null &&
                                              u.Email.ToLower() == email.ToLower());

                if (user == null)
                {
                    // Don't reveal whether the email exists (security)
                    TempData["InfoMessage"] =
                        "If the email is registered, a verification code will be sent to it.";
                    return RedirectToAction("ForgotPassword");
                }

                if (string.IsNullOrEmpty(user.Email))
                {
                    TempData["ErrorMessage"] =
                        "No email address associated with this account. Please contact administrator.";
                    return RedirectToAction("ForgotPassword");
                }

                // Check account status
                if (user.Status?.ToLower() != "active" &&
                    user.Userstatus?.ToLower() != "active")
                {
                    TempData["ErrorMessage"] =
                        "Your account is not active. Please contact administrator.";
                    return RedirectToAction("ForgotPassword");
                }

                // Generate 6-digit verification code
                var verificationCode = GenerateVerificationCode();
                var codeExpiry = DateTime.Now.AddMinutes(10);

                // ============================================================
                // Session keys are keyed on EMAIL (lower-case)
                // ============================================================
                var emailKey = user.Email.ToLowerInvariant();
                HttpContext.Session.SetString($"ResetCode_{emailKey}", verificationCode);
                HttpContext.Session.SetString($"ResetCodeExpiry_{emailKey}", codeExpiry.ToString("O"));
                HttpContext.Session.SetString($"ResetUsername_{emailKey}", user.UserName ?? "");

                // Also keep in TempData for the redirect to VerifyCode
                TempData["ResetEmail"] = user.Email;
                TempData["ResetUsername"] = user.UserName;

                // ============================================================
                // Send OTP — include the resolved username in the email body
                // ============================================================
                var emailService = HttpContext.RequestServices.GetService<IEmailService>();
                if (emailService != null)
                {
                    var emailSent = await emailService.SendPasswordResetCodeAsync(
                        user.Email, user.UserName, verificationCode);

                    if (emailSent)
                    {
                        TempData["SuccessMessage"] =
                            $"Verification code sent to {MaskEmail(user.Email)}. " +
                            $"Check your inbox — the email tells you which account it belongs to.";
                        return RedirectToAction("VerifyCode", new { email = user.Email });
                    }

                    TempData["ErrorMessage"] =
                        "Failed to send verification email. Please try again later.";
                    return RedirectToAction("ForgotPassword");
                }

                // DEV MODE
                _logger.LogWarning(
                    $"Email service not configured. Reset code for {user.Email} " +
                    $"(username={user.UserName}): {verificationCode}");
                TempData["SuccessMessage"] =
                    $"[DEV MODE] Verification code for {user.UserName}: {verificationCode}";
                return RedirectToAction("VerifyCode", new { email = user.Email });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in ForgotPassword");
                TempData["ErrorMessage"] = "An error occurred. Please try again.";
                return View(model);
            }
        }

        // GET: /Account/VerifyCode
        [HttpGet]
        public IActionResult VerifyCode(string email)
        {
            if (User.Identity.IsAuthenticated)
            {
                return RedirectToAction("Index", "Home");
            }

            if (string.IsNullOrEmpty(email))
            {
                return RedirectToAction("ForgotPassword");
            }

            // Resolve the username for display purposes
            var emailKey = email.ToLowerInvariant();
            var username = HttpContext.Session.GetString($"ResetUsername_{emailKey}");

            var model = new VerifyCodeVm
            {
                Email = email,
                Username = username
            };

            return View(model);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> VerifyCode(VerifyCodeVm model)
        {
            if (!ModelState.IsValid)
            {
                return View(model);
            }

            try
            {
                var emailKey = model.Email.ToLowerInvariant();

                // Recover the username for display and to key the next step
                var username = HttpContext.Session.GetString($"ResetUsername_{emailKey}") ?? "";
                model.Username = username;

                var storedCode = HttpContext.Session.GetString($"ResetCode_{emailKey}");
                var expiryStr = HttpContext.Session.GetString($"ResetCodeExpiry_{emailKey}");

                if (string.IsNullOrEmpty(storedCode) || string.IsNullOrEmpty(expiryStr))
                {
                    TempData["ErrorMessage"] =
                        "No verification code found. Please request a new code.";
                    return RedirectToAction("ForgotPassword");
                }

                if (DateTime.TryParse(expiryStr, out var expiry) && expiry < DateTime.Now)
                {
                    HttpContext.Session.Remove($"ResetCode_{emailKey}");
                    HttpContext.Session.Remove($"ResetCodeExpiry_{emailKey}");
                    HttpContext.Session.Remove($"ResetUsername_{emailKey}");
                    TempData["ErrorMessage"] =
                        "Verification code has expired. Please request a new code.";
                    return RedirectToAction("ForgotPassword");
                }

                if (storedCode != model.Code)
                {
                    ModelState.AddModelError("Code", "Invalid verification code. Please try again.");
                    return View(model);
                }

                // Valid — clear code, flag the email as verified
                HttpContext.Session.Remove($"ResetCode_{emailKey}");
                HttpContext.Session.Remove($"ResetCodeExpiry_{emailKey}");
                HttpContext.Session.SetString($"VerifiedForReset_{emailKey}", "true");

                TempData["SuccessMessage"] =
                    "Code verified successfully. Please enter your new password.";
                return RedirectToAction("ResetPassword", new { email = model.Email });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in VerifyCode");
                TempData["ErrorMessage"] = "An error occurred. Please try again.";
                return View(model);
            }
        }


        // POST: /Account/VerifyMember
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> VerifyMember(VerifyCodeVm model)
        {
            if (!ModelState.IsValid)
            {
                return View(model);
            }

            try
            {
                ViewBag.RequestPin = false;
                var reqpin = HttpContext.Session.GetString($"PinSetFor_{model.Username}");
                if(string.IsNullOrEmpty(reqpin) || reqpin == "false")
                {
                    if(model.SetPin.ToLower() == "true")
                    {
                        //var member = await _context.Members.AsNoTracking().FirstOrDefaultAsync(m => m.MemberNo == model.Username);
                        var member = await _context.Members
                           .AsNoTracking()
                           .Where(m => m.MemberNo == model.Username)
                           .Select(m => new Member
                           {
                               Id = m.Id,
                               MemberNo = m.MemberNo,
                               Surname = m.Surname,
                               OtherNames = m.OtherNames,
                               UserName = m.UserName,
                               Email = m.Email,
                               Employer = m.Employer,
                               CompanyCode = m.CompanyCode,
                               Pin = m.Pin,
                               Status = m.Status,
                               Idno = m.Idno
                           })
                           .FirstOrDefaultAsync();

                        if (member != null)
                        {
                            if(EncryptionHelper.Decrypt(member.Pin) == model.Code)
                            {
                                HttpContext.Session.SetString($"PinSetFor_{model.Username}", "true");
                                return await SendCode(member);
                            }
                            else
                            {
                                TempData["ErrorMessage"] = "Invalid pin for verification.";
                                return Redirect("/Account/VerifyMember?requestpin=true&user=" + EncryptionHelper.Encrypt(member.MemberNo));
                                //ViewBag.RequestPin = true;
                                //return View(model);
                            }
                        }
                    }
                    else
                    {
                        //ViewBag.RequestPin = true;
                        //return View(model);
                    }
                    //HttpContext.Session.SetString($"PinSetFor_{model.Username}", "true");
                        
                }
                // Retrieve stored code and expiry
                var storedCode = HttpContext.Session.GetString($"ResetCode_{model.Username}");
                var expiryStr = HttpContext.Session.GetString($"ResetCodeExpiry_{model.Username}");

                if (string.IsNullOrEmpty(storedCode) || string.IsNullOrEmpty(expiryStr))
                {
                    TempData["ErrorMessage"] = "No verification code found. Please request a new code.";
                    return RedirectToAction("MemberLogin");
                }

                // Check if code has expired
                if (DateTime.TryParse(expiryStr, out var expiry) && expiry < DateTime.Now)
                {
                    // Clear expired code
                    HttpContext.Session.Remove($"ResetCode_{model.Username}");
                    HttpContext.Session.Remove($"ResetCodeExpiry_{model.Username}");
                    TempData["ErrorMessage"] = "Verification code has expired. Please request a new code.";
                    return RedirectToAction("MemberLogin");
                }

                // Verify code
                if (storedCode != model.Code)
                {
                    ModelState.AddModelError("Code", "Invalid verification code. Please try again.");
                    return View(model);
                }

                // Code is valid - clear it from session
                HttpContext.Session.Remove($"ResetCode_{model.Username}");
                HttpContext.Session.Remove($"PinSetFor_{model.Username}");
                HttpContext.Session.Remove($"ResetCodeExpiry_{model.Username}");

                // Store that user is verified for password reset
                HttpContext.Session.SetString($"VerifiedForReset_{model.Username}", "true");

                TempData["SuccessMessage"] = "Code verified successfully. Please enter your new password.";
                return await setMemberSession(model.Username);
                //return RedirectToAction("ResetPassword", new { username = model.Username });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in VerifyCode");
                TempData["ErrorMessage"] = "An error occurred. Please try again.";
                return View(model);
            }
        }

        [HttpGet]
        public IActionResult ResetPassword(string email)
        {
            if (User.Identity.IsAuthenticated)
            {
                return RedirectToAction("Index", "Home");
            }

            if (string.IsNullOrEmpty(email))
            {
                return RedirectToAction("ForgotPassword");
            }

            var emailKey = email.ToLowerInvariant();
            var isVerified = HttpContext.Session.GetString($"VerifiedForReset_{emailKey}");
            if (isVerified != "true")
            {
                TempData["ErrorMessage"] = "Please verify your code first.";
                return RedirectToAction("ForgotPassword");
            }

            var username = HttpContext.Session.GetString($"ResetUsername_{emailKey}");

            var model = new ResetPasswordVm
            {
                Email = email,
                Username = username
            };

            return View(model);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ResetPassword(ResetPasswordVm model)
        {
            if (!ModelState.IsValid)
            {
                return View(model);
            }

            try
            {
                var emailKey = model.Email.ToLowerInvariant();
                var isVerified = HttpContext.Session.GetString($"VerifiedForReset_{emailKey}");
                if (isVerified != "true")
                {
                    TempData["ErrorMessage"] = "Please verify your code first.";
                    return RedirectToAction("ForgotPassword");
                }

                // Look up user by EMAIL
                var user = await _context.UserAccounts1
                    .FirstOrDefaultAsync(u => u.Email != null &&
                                              u.Email.ToLower() == emailKey);

                if (user == null)
                {
                    TempData["ErrorMessage"] = "User not found.";
                    return RedirectToAction("ForgotPassword");
                }

                user.Password = HashPassword(model.NewPassword);

                if (user.IsLocked == true)
                {
                    user.IsLocked = false;
                }
                user.FailedAttempts = 0;
                user.PasswordStatus = "Active";
                user.PassExpire = "No";

                await _context.SaveChangesAsync();

                _logger.LogInformation(
                    "Password reset for user {UserName} (ID: {UserId}) via email {Email}",
                    user.UserName, user.UserId, user.Email);

                // Clear verification session
                HttpContext.Session.Remove($"VerifiedForReset_{emailKey}");
                HttpContext.Session.Remove($"ResetUsername_{emailKey}");

                TempData["SuccessMessage"] =
                    "Password reset successfully! Please login with your new password.";
                return RedirectToAction("Login");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error resetting password for email {model.Email}");
                TempData["ErrorMessage"] =
                    "An error occurred while resetting password. Please try again.";
                return View(model);
            }
        }

        // Helper method to generate 6-digit code
        private string GenerateVerificationCode()
        {
            var random = new Random();
            return random.Next(100000, 999999).ToString();
        }

        // Helper method to mask email for display
        private string MaskEmail(string email)
        {
            if (string.IsNullOrEmpty(email) || !email.Contains("@"))
                return email;

            var parts = email.Split('@');
            var username = parts[0];
            var domain = parts[1];

            if (username.Length <= 3)
                return $"{username[0]}***@{domain}";

            var maskedUsername = username.Substring(0, 3) + new string('*', username.Length - 3);
            return $"{maskedUsername}@{domain}";
        }


        // ============= SUPER ADMIN APPROVAL METHODS =============
        // ============================================================
        // POST: /Account/ApproveUser - FIXED (Without Blockchain)
        // ============================================================
        [HttpPost]
        [Authorize]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ApproveUser(int userId)
        {
            try
            {
                var currentUserRole = User.FindFirstValue(ClaimTypes.Role);
                var currentUserGroup = User.FindFirstValue("UserGroup");

                // Only Super Admin can approve
                bool isSuperAdmin = currentUserRole == "Super Admin" ||
                                    currentUserGroup == "Super Admin" ||
                                    currentUserRole == "SuperAdmin";

                if (!isSuperAdmin)
                {
                    return Json(new
                    {
                        success = false,
                        message = "Access denied. Only Super Administrators can approve users."
                    });
                }

                var user = await _context.UserAccounts1.FindAsync(userId);
                if (user == null)
                {
                    return Json(new { success = false, message = "User not found" });
                }

                // Check if user is already approved
                if (user.Status == "Active" && user.ApprovalStatus == "Approved")
                {
                    return Json(new
                    {
                        success = false,
                        message = $"User '{user.UserName}' is already approved."
                    });
                }

                // Update status to Active
                user.Status = "Active";
                user.Userstatus = "Active";
                user.ApprovalStatus = "Approved";
                user.IsLocked = false;
                user.FailedAttempts = 0;

                // ✅ Save changes WITHOUT blockchain transaction
                await _context.SaveChangesAsync();

                _logger.LogInformation($"User {user.UserName} (ID: {user.UserId}) approved by {User.Identity?.Name}");

                // Return success with user details
                return Json(new
                {
                    success = true,
                    message = $"✅ User '{user.UserName}' has been approved successfully! They can now log in.",
                    userName = user.UserName,
                    userId = user.UserId
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error approving user {userId}");
                return Json(new
                {
                    success = false,
                    message = $"Error approving user: {ex.Message}"
                });
            }
        }

        // ============================================================
        // POST: /Account/RejectUser - FIXED (Without Blockchain)
        // ============================================================
        [HttpPost]
        [Authorize]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> RejectUser(int userId, string reason)
        {
            try
            {
                var currentUserRole = User.FindFirstValue(ClaimTypes.Role);
                var currentUserGroup = User.FindFirstValue("UserGroup");

                bool isSuperAdmin = currentUserRole == "Super Admin" ||
                                    currentUserGroup == "Super Admin" ||
                                    currentUserRole == "SuperAdmin";

                if (!isSuperAdmin)
                {
                    return Json(new
                    {
                        success = false,
                        message = "Access denied. Only Super Administrators can reject users."
                    });
                }

                var user = await _context.UserAccounts1.FindAsync(userId);
                if (user == null)
                {
                    return Json(new { success = false, message = "User not found" });
                }

                // Check if user is already rejected
                if (user.Status == "Rejected")
                {
                    return Json(new
                    {
                        success = false,
                        message = $"User '{user.UserName}' is already rejected."
                    });
                }

                // Update status to Rejected
                user.Status = "Rejected";
                user.Userstatus = "Rejected";
                user.ApprovalStatus = "Rejected";

                await _context.SaveChangesAsync();

                _logger.LogInformation($"User {user.UserName} (ID: {user.UserId}) rejected by {User.Identity?.Name}. Reason: {reason}");

                return Json(new
                {
                    success = true,
                    message = $"❌ User '{user.UserName}' has been rejected.",
                    userName = user.UserName,
                    userId = user.UserId
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error rejecting user {userId}");
                return Json(new
                {
                    success = false,
                    message = $"Error rejecting user: {ex.Message}"
                });
            }
        }

        // ============================================================
        // POST: /Account/BulkApproveUsers - FIXED (Without Blockchain)
        // ============================================================
        [HttpPost]
        [Authorize]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> BulkApproveUsers([FromBody] List<int> userIds)
        {
            try
            {
                var currentUserRole = User.FindFirstValue(ClaimTypes.Role);
                var currentUserGroup = User.FindFirstValue("UserGroup");

                bool isSuperAdmin = currentUserRole == "Super Admin" ||
                                    currentUserGroup == "Super Admin" ||
                                    currentUserRole == "SuperAdmin";

                if (!isSuperAdmin)
                {
                    return Json(new
                    {
                        success = false,
                        message = "Access denied. Only Super Administrators can approve users."
                    });
                }

                if (userIds == null || !userIds.Any())
                {
                    return Json(new
                    {
                        success = false,
                        message = "No users selected for approval."
                    });
                }

                var users = await _context.UserAccounts1
                    .Where(u => userIds.Contains(u.UserId))
                    .ToListAsync();

                if (!users.Any())
                {
                    return Json(new
                    {
                        success = false,
                        message = "No valid users found."
                    });
                }

                int approvedCount = 0;
                var approvedUsers = new List<string>();

                foreach (var user in users)
                {
                    // Skip if already approved
                    if (user.Status == "Active" && user.ApprovalStatus == "Approved")
                        continue;

                    user.Status = "Active";
                    user.Userstatus = "Active";
                    user.ApprovalStatus = "Approved";
                    user.IsLocked = false;
                    user.FailedAttempts = 0;
                    approvedCount++;
                    approvedUsers.Add(user.UserName ?? user.UserLoginId);
                }

                await _context.SaveChangesAsync();

                _logger.LogInformation($"{approvedCount} users bulk approved by {User.Identity?.Name}");

                return Json(new
                {
                    success = true,
                    message = $"✅ Successfully approved {approvedCount} user(s): {string.Join(", ", approvedUsers)}",
                    approvedCount = approvedCount,
                    approvedUsers = approvedUsers
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in bulk user approval");
                return Json(new
                {
                    success = false,
                    message = $"Error in bulk approval: {ex.Message}"
                });
            }
        }




        // ============================================================
        // GET: /Account/PendingApprovals
        // ============================================================
        [HttpGet]
        [Authorize]
        public async Task<IActionResult> PendingApprovals(string searchTerm)
        {
            try
            {
                var currentUserRole = User.FindFirstValue(ClaimTypes.Role);
                var currentUserGroup = User.FindFirstValue("UserGroup");

                // Only Super Admin can access this
                bool isSuperAdmin = currentUserRole == "Super Admin" ||
                                    currentUserGroup == "Super Admin" ||
                                    currentUserRole == "SuperAdmin";

                if (!isSuperAdmin)
                {
                    TempData["ErrorMessage"] = "Access denied. Only Super Administrators can approve users.";
                    return RedirectToAction("Index", "Home");
                }

                ViewBag.SearchTerm = searchTerm;

                // Get all pending users (Status = "Pending" or ApprovalStatus = "Pending")
                var query = _context.UserAccounts1
                    .Where(u => u.Status == "Pending" || u.ApprovalStatus == "Pending")
                    .AsQueryable();

                if (!string.IsNullOrEmpty(searchTerm))
                {
                    query = query.Where(u => u.UserName.Contains(searchTerm) ||
                                              u.Email.Contains(searchTerm) ||
                                              u.Phone.Contains(searchTerm) ||
                                              u.UserLoginId.Contains(searchTerm));
                }

                var pendingUsers = await query
                    .OrderByDescending(u => u.DateCreated)
                    .Select(u => new PendingUserDTO
                    {
                        UserId = u.UserId,
                        UserName = u.UserName ?? "Unknown",
                        UserLoginId = u.UserLoginId ?? "",
                        Email = u.Email ?? "",
                        Phone = u.Phone ?? "",
                        Department = u.Department ?? "",
                        UserGroup = u.UserGroup ?? "Member",
                        CompanyCode = u.CompanyCode ?? "",
                        CompanyName = _context.Companies
                            .Where(c => c.CompanyCode == u.CompanyCode)
                            .Select(c => c.CompanyName)
                            .FirstOrDefault() ?? "Unknown",
                        DateCreated = u.DateCreated ?? DateTime.Now,
                        SubCounty = u.SubCounty ?? "",
                        Ward = u.Ward ?? ""
                    })
                    .ToListAsync();

                ViewBag.PendingCount = pendingUsers.Count;
                return View(pendingUsers);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading pending approvals");
                TempData["ErrorMessage"] = "Error loading pending approvals";
                return View(new List<PendingUserDTO>());
            }
        }

        // GET: /Account/LockedUsers
        [HttpGet]
        [Authorize]
        public async Task<IActionResult> LockedUsers(string searchTerm)
        {
            try
            {
                var currentUserRole = User.FindFirstValue(ClaimTypes.Role);
                var currentUserGroup = User.FindFirstValue("UserGroup");

                // Only Super Admin can view locked users
                bool isSuperAdmin = currentUserRole == "Super Admin" || currentUserGroup == "Super Admin";

                if (!isSuperAdmin)
                {
                    TempData["ErrorMessage"] = "Access denied. Only Super Administrators can view locked users.";
                    return RedirectToAction("Index", "Home");
                }

                ViewBag.SearchTerm = searchTerm;

                var query = _context.UserAccounts1
                    .Where(u => u.IsLocked == true)
                    .AsQueryable();

                if (!string.IsNullOrEmpty(searchTerm))
                {
                    query = query.Where(u => u.UserName.Contains(searchTerm) ||
                                              u.Email.Contains(searchTerm) ||
                                              u.Phone.Contains(searchTerm));
                }

                var lockedUsers = await query
                    .OrderByDescending(u => u.DateCreated)
                    .Select(u => new LockedUserDTO
                    {
                        UserId = u.UserId,
                        UserName = u.UserName,
                        UserLoginId = u.UserLoginId,
                        Email = u.Email ?? "",
                        Phone = u.Phone ?? "",
                        Department = u.Department ?? "",
                        UserGroup = u.UserGroup ?? "Member",
                        CompanyCode = u.CompanyCode ?? "",
                        CompanyName = _context.Companies
                            .Where(c => c.CompanyCode == u.CompanyCode)
                            .Select(c => c.CompanyName)
                            .FirstOrDefault() ?? "Unknown",
                        FailedAttempts = u.FailedAttempts ?? 0,
                        //LockedDate = u.ModifiedAt ?? u.DateCreated,
                        LockReason = u.FailedAttempts >= 5 ? "Too many failed login attempts" : "Manually locked"
                    })
                    .ToListAsync();

                ViewBag.LockedCount = lockedUsers.Count;
                return View(lockedUsers);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading locked users");
                TempData["ErrorMessage"] = "Error loading locked users";
                return View(new List<LockedUserDTO>());
            }
        }

        // POST: /Account/UnlockUser (Updated for Super Admin only)
        [HttpPost]
        [Authorize]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UnlockUser(int userId)
        {
            try
            {
                var currentUserRole = User.FindFirstValue(ClaimTypes.Role);
                var currentUserGroup = User.FindFirstValue("UserGroup");

                // Only Super Admin can unlock users
                bool isSuperAdmin = currentUserRole == "Super Admin" || currentUserGroup == "Super Admin";

                if (!isSuperAdmin)
                {
                    return Json(new { success = false, message = "Access denied. Only Super Administrators can unlock users." });
                }

                var user = await _context.UserAccounts1.FindAsync(userId);
                if (user == null)
                {
                    return Json(new { success = false, message = "User not found" });
                }

                // Unlock the user
                user.IsLocked = false;
                user.FailedAttempts = 0;

                // If status was Locked, set to Active
                if (user.Status == "Locked")
                {
                    user.Status = "Active";
                    user.Userstatus = "Active";
                }

                // Record unlock in blockchain
                var blockchainData = new
                {
                    Action = "USER_UNLOCKED",
                    UserId = user.UserId,
                    UserName = user.UserName,
                    UnlockedBy = User.Identity?.Name,
                    UnlockedAt = DateTime.Now
                };

                var blockchainTx = new BlockchainTransaction
                {
                    TransactionId = Guid.NewGuid().ToString(),
                    TransactionType = "USER_UNLOCKED",
                    MemberNo = user.MemberNo,
                    CompanyCode = user.CompanyCode,
                    Amount = 0,
                    Timestamp = DateTime.Now,
                    DataHash = await HashBlockchainDataAsync(blockchainData),
                    PayloadJson = JsonSerializer.Serialize(blockchainData),
                    OffChainReferenceId = user.UserId.ToString(),
                    Status = "CONFIRMED",
                    CreatedAt = DateTime.Now
                };

                _context.BlockchainTransactions.Add(blockchainTx);
                await _context.SaveChangesAsync();

                _logger.LogInformation($"User {user.UserName} (ID: {user.UserId}) unlocked by {User.Identity?.Name}");

                return Json(new { success = true, message = $"User '{user.UserName}' has been unlocked successfully." });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error unlocking user {userId}");
                return Json(new { success = false, message = $"Error unlocking user: {ex.Message}" });
            }
        }

        // POST: /Account/BulkApproveUsers
        [HttpPost]
        [Authorize]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> BulkApproveUsers(int[] userIds)
        {
            try
            {
                var currentUserRole = User.FindFirstValue(ClaimTypes.Role);
                var currentUserGroup = User.FindFirstValue("UserGroup");

                bool isSuperAdmin = currentUserRole == "Super Admin" || currentUserGroup == "Super Admin";

                if (!isSuperAdmin)
                {
                    return Json(new { success = false, message = "Access denied. Only Super Administrators can approve users." });
                }

                if (userIds == null || userIds.Length == 0)
                {
                    return Json(new { success = false, message = "No users selected for approval." });
                }

                var approvedCount = 0;
                var errors = new List<string>();

                foreach (var userId in userIds)
                {
                    var user = await _context.UserAccounts1.FindAsync(userId);
                    if (user != null && (user.Status == "Pending" || user.ApprovalStatus == "Pending"))
                    {
                        user.Status = "Active";
                        user.Userstatus = "Active";
                        user.ApprovalStatus = "Approved";
                        user.IsLocked = false;
                        user.FailedAttempts = 0;
                        approvedCount++;
                    }
                    else if (user != null)
                    {
                        errors.Add($"User '{user.UserName}' is not pending approval.");
                    }
                }

                await _context.SaveChangesAsync();

                var message = $"{approvedCount} user(s) approved successfully.";
                if (errors.Any())
                {
                    message += $" Errors: {string.Join("; ", errors)}";
                }

                _logger.LogInformation($"Bulk approval: {approvedCount} users approved by {User.Identity?.Name}");

                return Json(new { success = true, message = message, approvedCount = approvedCount });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in bulk approval");
                return Json(new { success = false, message = $"Error: {ex.Message}" });
            }
        }

        // Helper method for hashing blockchain data
        private async Task<string> HashBlockchainDataAsync(object data)
        {
            var json = JsonSerializer.Serialize(data);
            using var sha256 = SHA256.Create();
            var hashedBytes = await Task.Run(() => sha256.ComputeHash(Encoding.UTF8.GetBytes(json)));
            return Convert.ToBase64String(hashedBytes);
        }



        // ============================================================
        // LOGIN OTP VERIFICATION - Auto-verification on OTP entry
        // ============================================================

        [HttpGet]
        [Authorize]
        public async Task<IActionResult> LoginOTPVerification(string returnUrl = null)
        {
            var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
            var userName = User.Identity?.Name;
            var email = User.FindFirstValue("Email");

            _logger.LogInformation($"LoginOTPVerification GET: UserId={userId}, ReturnUrl={returnUrl}");

            // Check if user already has a valid OTP
            if (_otpService.HasValidOtp(userId))
            {
                _logger.LogInformation($"User {userId} already has valid OTP.");

                HttpContext.Session.SetString($"LoginOtpValidated_{userId}", "true");
                HttpContext.Session.SetString($"LoginOtpValidatedAt_{userId}", DateTime.UtcNow.ToString("O"));

                if (!string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl))
                {
                    return Redirect(returnUrl);
                }
                return RedirectToAction("Index", "Home");
            }

            // Clear any existing OTP for this user
            _otpService.ClearOtp(userId);

            // Generate new OTP
            var otp = _otpService.GenerateOtp(userId);
            var generatedOtpExpiry = _otpService.GetOtpExpiry(userId);

            _logger.LogInformation($"Generated new Login OTP for user {userId}. OTP: {otp}");

            // Send OTP via email
            var emailService = HttpContext.RequestServices.GetService<IEmailService>();
            string emailSentMessage = null;

            if (emailService != null)
            {
                var user = await _context.UserAccounts1.FirstOrDefaultAsync(u => u.UserId.ToString() == userId);
                if (user != null && !string.IsNullOrEmpty(user.Email))
                {
                    string maskedEmail = MaskEmail(user.Email);
                    var emailSent = await emailService.SendOtpAsync(user.Email, user.UserName, otp, 5);

                    if (emailSent)
                    {
                        _logger.LogInformation($"Login OTP sent to {user.Email} for user {user.UserName}");
                        emailSentMessage = $"✅ OTP has been sent to {maskedEmail}";
                        TempData["EmailSentMessage"] = emailSentMessage;
                    }
                    else
                    {
                        _logger.LogWarning($"Failed to send Login OTP email to {user.Email}");
                        emailSentMessage = "⚠️ Failed to send OTP email. Please try again or contact support.";
                        TempData["ErrorMessage"] = emailSentMessage;
                    }
                }
                else
                {
                    TempData["ErrorMessage"] = "No email address associated with this account. Please contact administrator.";
                }
            }
            else
            {
                // For development/testing - show code on screen
                _logger.LogWarning($"Email service not configured. Login OTP for {userId}: {otp}");
                TempData["EmailSentMessage"] = $"[DEV MODE] Login OTP: {otp}";
            }

            var remainingSeconds = _otpService.GetRemainingSeconds(userId);
            if (remainingSeconds <= 0)
            {
                remainingSeconds = 300;
            }

            var model = new OtpVerificationViewModel
            {
                ReturnUrl = returnUrl,
                UserId = userId,
                UserName = userName,
                Email = email,
                OtpExpiry = generatedOtpExpiry,
                IsOtpValid = false,
                RemainingSeconds = remainingSeconds
            };

            return View(model);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ValidateLoginOtp(OtpVerificationViewModel model)
        {
            var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);

            _logger.LogInformation($"=== ValidateLoginOtp START ===");
            _logger.LogInformation($"UserId: {userId}");
            _logger.LogInformation($"Otp: {model.Otp}");
            _logger.LogInformation($"IsAjaxRequest: {Request.Headers["X-Requested-With"] == "XMLHttpRequest"}");

            if (string.IsNullOrEmpty(userId))
            {
                _logger.LogWarning("ValidateLoginOtp: UserId is null or empty");
                TempData["ErrorMessage"] = "User not authenticated. Please login again.";

                if (Request.Headers["X-Requested-With"] == "XMLHttpRequest")
                {
                    return Json(new { success = false, message = "User not authenticated" });
                }
                return RedirectToAction("Login", "Account");
            }

            // Validate the OTP
            bool isValid = _otpService.ValidateOtp(userId, model.Otp);

            _logger.LogInformation($"ValidateLoginOtp: Validation result = {isValid} for user {userId}");

            if (isValid)
            {
                // Store OTP validation in session
                HttpContext.Session.SetString($"LoginOtpValidated_{userId}", "true");
                HttpContext.Session.SetString($"LoginOtpValidatedAt_{userId}", DateTime.UtcNow.ToString("O"));

                _logger.LogInformation($"ValidateLoginOtp: OTP validated successfully for user {userId}");
                TempData["SuccessMessage"] = "OTP validated successfully. Welcome!";

                // Clear the OTP after successful validation
                _otpService.ClearOtp(userId);

                // Determine redirect URL
                string redirectUrl;
                if (!string.IsNullOrEmpty(model.ReturnUrl) && Url.IsLocalUrl(model.ReturnUrl))
                {
                    redirectUrl = model.ReturnUrl;
                }
                else
                {
                    redirectUrl = Url.Action("Index", "Home");
                }

                // For AJAX requests, return JSON with redirect URL
                if (Request.Headers["X-Requested-With"] == "XMLHttpRequest")
                {
                    return Json(new
                    {
                        success = true,
                        redirectUrl = redirectUrl,
                        message = "OTP validated successfully!"
                    });
                }

                // For normal form submissions, redirect directly
                return Redirect(redirectUrl);
            }

            // OTP validation failed
            _logger.LogWarning($"ValidateLoginOtp: OTP validation failed for user {userId}");

            if (Request.Headers["X-Requested-With"] == "XMLHttpRequest")
            {
                return Json(new
                {
                    success = false,
                    message = "Invalid OTP. Please try again.",
                    remainingSeconds = _otpService.GetRemainingSeconds(userId)
                });
            }

            ModelState.AddModelError("Otp", "Invalid OTP. Please try again.");
            model.RemainingSeconds = _otpService.GetRemainingSeconds(userId);
            model.OtpExpiry = _otpService.GetOtpExpiry(userId);

            return View("LoginOTPVerification", model);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ResendLoginOtp(string userId)
        {
            try
            {
                _logger.LogInformation($"ResendLoginOtp: UserId={userId}");

                if (string.IsNullOrEmpty(userId))
                {
                    return Json(new { success = false, message = "User ID is required." });
                }

                var currentUserId = User.FindFirstValue(ClaimTypes.NameIdentifier);
                if (userId != currentUserId)
                {
                    _logger.LogWarning($"ResendLoginOtp: Unauthorized access. UserId={userId}, CurrentUserId={currentUserId}");
                    return Json(new { success = false, message = "Unauthorized access." });
                }

                // Clear existing OTP
                _otpService.ClearOtp(userId);

                // Generate new OTP
                var otp = _otpService.GenerateOtp(userId);
                var resendOtpExpiry = _otpService.GetOtpExpiry(userId);

                _logger.LogInformation($"ResendLoginOtp: New OTP generated for user {userId}. OTP: {otp}, Expiry: {resendOtpExpiry:HH:mm:ss}");

                // Send OTP via email
                var emailService = HttpContext.RequestServices.GetService<IEmailService>();
                var user = await _context.UserAccounts1.FirstOrDefaultAsync(u => u.UserId.ToString() == userId);

                if (user == null)
                {
                    return Json(new { success = false, message = "User not found." });
                }

                if (string.IsNullOrEmpty(user.Email))
                {
                    return Json(new { success = false, message = "No email address associated with this account." });
                }

                var emailSent = await emailService.SendOtpAsync(user.Email, user.UserName, otp, 5);

                if (emailSent)
                {
                    var remainingSeconds = _otpService.GetRemainingSeconds(userId);
                    _logger.LogInformation($"ResendLoginOtp: RemainingSeconds={remainingSeconds}");

                    return Json(new
                    {
                        success = true,
                        message = "New OTP has been sent to your email.",
                        expiry = resendOtpExpiry,
                        remainingSeconds = remainingSeconds
                    });
                }
                else
                {
                    return Json(new
                    {
                        success = false,
                        message = "Failed to send OTP. Please try again or contact administrator."
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error resending Login OTP for user {userId}");
                return Json(new { success = false, message = "An error occurred. Please try again." });
            }
        }


        // ============================================================
        // POST: /Account/ResendResetCode
        // Resends the password-reset OTP for an anonymous user.
        // ============================================================
        [HttpPost]
        [AllowAnonymous]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ResendResetCode(string username)
        {
            try
            {
                _logger.LogInformation($"ResendResetCode: Username={username}");

                if (string.IsNullOrWhiteSpace(username))
                {
                    return Json(new { success = false, message = "Username is required." });
                }

                // ============================================================
                // SERVER-SIDE COOLDOWN (5 minutes per username per session)
                // Prevents abuse even if client-side checks are bypassed.
                // ============================================================
                const int CooldownSeconds = 300; // 5 minutes

                var lastSentKey = $"ResetCodeLastSent_{username}";
                var lastSentStr = HttpContext.Session.GetString(lastSentKey);

                if (!string.IsNullOrEmpty(lastSentStr) &&
                    DateTime.TryParse(lastSentStr, null,
                        System.Globalization.DateTimeStyles.RoundtripKind,
                        out var lastSent))
                {
                    // Normalize to UTC to avoid timezone drift
                    lastSent = lastSent.ToUniversalTime();
                    var elapsed = DateTime.UtcNow - lastSent;

                    if (elapsed.TotalSeconds < CooldownSeconds)
                    {
                        var remainingSeconds = (int)Math.Ceiling(CooldownSeconds - elapsed.TotalSeconds);
                        if (remainingSeconds < 1) remainingSeconds = 1;

                        var remainingMinutes = Math.Ceiling(remainingSeconds / 60.0);
                        var minutesText = remainingMinutes == 1
                            ? "1 minute"
                            : $"{remainingMinutes:0} minute{(remainingMinutes == 1 ? "" : "s")}";

                        _logger.LogWarning(
                            $"ResendResetCode: Rate limit hit for {username}. Wait {remainingSeconds}s ({minutesText}).");

                        return Json(new
                        {
                            success = false,
                            message = $"Please wait {minutesText} before requesting another code.",
                            remainingSeconds = remainingSeconds,
                            remainingMinutes = remainingMinutes
                        });
                    }
                }

                // Look up the user
                var user = await _context.UserAccounts1
                    .FirstOrDefaultAsync(u => u.UserName == username);

                // For security, don't reveal whether the user exists.
                if (user == null)
                {
                    // Return success to avoid user enumeration, but don't send anything.
                    return Json(new
                    {
                        success = true,
                        message = "If the account exists, a new verification code has been sent.",
                        remainingSeconds = CooldownSeconds,
                        remainingMinutes = CooldownSeconds / 60
                    });
                }

                if (string.IsNullOrEmpty(user.Email))
                {
                    return Json(new
                    {
                        success = false,
                        message = "No email address associated with this account. Please contact administrator."
                    });
                }

                if (user.Status?.ToLower() != "active" && user.Userstatus?.ToLower() != "active")
                {
                    return Json(new
                    {
                        success = false,
                        message = "Your account is not active. Please contact administrator."
                    });
                }

                // Generate a fresh 6-digit code (10-minute window, matches ForgotPassword)
                var verificationCode = GenerateVerificationCode();
                var codeExpiry = DateTime.Now.AddMinutes(10);

                // Store in the SAME session keys that VerifyCode POST reads
                HttpContext.Session.SetString($"ResetCode_{username}", verificationCode);
                HttpContext.Session.SetString($"ResetCodeExpiry_{username}", codeExpiry.ToString("O"));

                // Record timestamp for server-side cooldown (always UTC, roundtrip format)
                HttpContext.Session.SetString(lastSentKey, DateTime.UtcNow.ToString("O"));

                // Send using the password-reset email template
                var emailService = HttpContext.RequestServices.GetService<IEmailService>();
                if (emailService == null)
                {
                    _logger.LogWarning($"Email service not configured. Reset code for {username}: {verificationCode}");
                    return Json(new
                    {
                        success = true,
                        message = $"[DEV MODE] Verification code: {verificationCode}",
                        remainingSeconds = CooldownSeconds,
                        remainingMinutes = CooldownSeconds / 60
                    });
                }

                var emailSent = await emailService.SendVerificationCodeAsync(
                    user.Email, user.UserName, verificationCode);

                if (!emailSent)
                {
                    return Json(new
                    {
                        success = false,
                        message = "Failed to send verification email. Please try again later."
                    });
                }

                _logger.LogInformation(
                    $"ResendResetCode: New code sent to {MaskEmail(user.Email)} for user {username}");

                return Json(new
                {
                    success = true,
                    message = $"A new verification code has been sent to {MaskEmail(user.Email)}.",
                    remainingSeconds = CooldownSeconds,
                    remainingMinutes = CooldownSeconds / 60
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error resending reset code for {username}");
                return Json(new { success = false, message = "An error occurred. Please try again." });
            }
        }



        [HttpGet]
        [Authorize]
        public async Task<IActionResult> OtpVerification(string returnUrl = null)
        {
            var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
            var userName = User.Identity?.Name;

            _logger.LogInformation($"OtpVerification GET: UserId={userId}, ReturnUrl={returnUrl}");

            // ============================================================
            // ✅ ALWAYS GENERATE A NEW OTP - No auto-validation
            // ============================================================

            // Clear any existing OTP for this user
            _otpService.ClearOtp(userId);

            // Generate new OTP
            var otp = _otpService.GenerateOtp(userId);
            var generatedOtpExpiry = _otpService.GetOtpExpiry(userId);

            _logger.LogInformation($"Generated new OTP for user {userId}. OTP: {otp}");

            // Send OTP via email
            var emailService = HttpContext.RequestServices.GetService<IEmailService>();
            string emailSentMessage = null;

            if (emailService != null)
            {
                var user = await _context.UserAccounts1.FirstOrDefaultAsync(u => u.UserId.ToString() == userId);
                if (user != null && !string.IsNullOrEmpty(user.Email))
                {
                    string maskedEmail = MaskEmail(user.Email);
                    //var emailSent = await emailService.SendOtpAsync(user.Email, user.UserName, otp, 5);
                    var emailSent = await emailService.SendLoanDisbursementVerificationCodeAsync(user.Email, user.UserName, otp);

                    if (emailSent)
                    {
                        _logger.LogInformation($"OTP sent to {user.Email} for user {user.UserName}");
                        emailSentMessage = $"✅ OTP has been sent to {maskedEmail}";
                        TempData["EmailSentMessage"] = emailSentMessage;
                    }
                    else
                    {
                        _logger.LogWarning($"Failed to send OTP email to {user.Email}");
                        emailSentMessage = "⚠️ Failed to send OTP email. Please try again or contact support.";
                        TempData["ErrorMessage"] = emailSentMessage;
                    }
                }
                else
                {
                    TempData["ErrorMessage"] = "No email address associated with this account. Please contact administrator.";
                }
            }
            else
            {
                // For development/testing - show code on screen
                _logger.LogWarning($"Email service not configured. Verification code for {userId}: {otp}");
                TempData["EmailSentMessage"] = $"[DEV MODE] OTP: {otp}";
            }

            var remainingSeconds = _otpService.GetRemainingSeconds(userId);
            if (remainingSeconds <= 0)
            {
                remainingSeconds = 300;
            }

            // ============================================================
            // ✅ CLEAR ALL PREVIOUS VALIDATION FLAGS
            // ============================================================
            HttpContext.Session.Remove($"OtpValidated_{userId}");
            HttpContext.Session.Remove($"OtpValidatedAt_{userId}");
            HttpContext.Session.Remove($"OtpPageAccess_{userId}");

            var model = new OtpVerificationViewModel
            {
                ReturnUrl = returnUrl,
                UserId = userId,
                UserName = userName,
                OtpExpiry = generatedOtpExpiry,
                IsOtpValid = false,
                RemainingSeconds = remainingSeconds,
                RequireOtp = true
            };

            return View(model);
        }

        // AccountController.cs - Updated ValidateOtp

        [HttpPost]
        [Authorize]
        [ValidateAntiForgeryToken]
        public IActionResult ValidateOtp(OtpVerificationViewModel model)
        {
            var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);

            _logger.LogInformation($"=== ValidateOtp START ===");
            _logger.LogInformation($"UserId: {userId}");
            _logger.LogInformation($"Otp: {model.Otp}");

            // Check if user is authenticated
            if (string.IsNullOrEmpty(userId))
            {
                _logger.LogWarning("ValidateOtp: UserId is null or empty");
                TempData["ErrorMessage"] = "User not authenticated. Please login again.";
                return RedirectToAction("Login", "Account");
            }

            // Validate model state
            if (!ModelState.IsValid)
            {
                _logger.LogWarning($"ValidateOtp: ModelState invalid for user {userId}");
                model.RemainingSeconds = _otpService.GetRemainingSeconds(userId);
                model.OtpExpiry = _otpService.GetOtpExpiry(userId);
                return View("OtpVerification", model);
            }

            // Check if OTP is empty
            if (string.IsNullOrEmpty(model.Otp))
            {
                ModelState.AddModelError("Otp", "OTP is required.");
                model.RemainingSeconds = _otpService.GetRemainingSeconds(userId);
                model.OtpExpiry = _otpService.GetOtpExpiry(userId);
                return View("OtpVerification", model);
            }

            // Check expiry first
            var remainingSeconds = _otpService.GetRemainingSeconds(userId);
            if (remainingSeconds <= 0)
            {
                _logger.LogWarning($"ValidateOtp: OTP has expired for user {userId}");
                ModelState.AddModelError("Otp", "OTP has expired. Please click 'Resend OTP' to get a new one.");
                model.RemainingSeconds = 0;
                model.OtpExpiry = _otpService.GetOtpExpiry(userId);
                return View("OtpVerification", model);
            }

            // Validate OTP
            bool isValid = _otpService.ValidateOtp(userId, model.Otp);

            _logger.LogInformation($"ValidateOtp: Validation result = {isValid} for user {userId}");

            if (isValid)
            {
                // ============================================================
                // ✅ CREATE A ONE-TIME ACCESS TOKEN
                // ============================================================
                var accessToken = Guid.NewGuid().ToString();

                // Store the token in session
                HttpContext.Session.SetString($"OtpValidated_{userId}", "true");
                HttpContext.Session.SetString($"OtpValidatedAt_{userId}", DateTime.UtcNow.ToString("O"));
                HttpContext.Session.SetString($"OtpPageAccess_{userId}", accessToken);

                _logger.LogInformation($"ValidateOtp: OTP validated successfully for user {userId}");

                TempData["SuccessMessage"] = "OTP validated successfully. Access granted.";

                // ============================================================
                // ✅ REDIRECT WITH TOKEN IN URL
                // ============================================================
                if (!string.IsNullOrEmpty(model.ReturnUrl) && Url.IsLocalUrl(model.ReturnUrl))
                {
                    var separator = model.ReturnUrl.Contains("?") ? "&" : "?";
                    var redirectUrl = $"{model.ReturnUrl}{separator}otpAccess={accessToken}";
                    return Redirect(redirectUrl);
                }

                return RedirectToAction("PendingDisbursement", "LoanMvc", new { otpAccess = accessToken });
            }

            // OTP validation failed
            _logger.LogWarning($"ValidateOtp: OTP validation failed for user {userId}");

            ModelState.AddModelError("Otp", "Invalid OTP. Please try again.");

            model.RemainingSeconds = _otpService.GetRemainingSeconds(userId);
            model.OtpExpiry = _otpService.GetOtpExpiry(userId);

            return View("OtpVerification", model);
        }


        [HttpPost]
        [Authorize]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ResendOtp(string userId)
        {
            try
            {
                _logger.LogInformation($"ResendOtp: UserId={userId}");

                if (string.IsNullOrEmpty(userId))
                {
                    return Json(new { success = false, message = "User ID is required." });
                }

                var currentUserId = User.FindFirstValue(ClaimTypes.NameIdentifier);
                if (userId != currentUserId)
                {
                    _logger.LogWarning($"ResendOtp: Unauthorized access. UserId={userId}, CurrentUserId={currentUserId}");
                    return Json(new { success = false, message = "Unauthorized access." });
                }

                // Clear existing OTP
                _otpService.ClearOtp(userId);

                // Generate new OTP
                var otp = _otpService.GenerateOtp(userId);
                var resendOtpExpiry = _otpService.GetOtpExpiry(userId);

                _logger.LogInformation($"ResendOtp: New OTP generated for user {userId}. OTP: {otp}, Expiry: {resendOtpExpiry:HH:mm:ss}");

                // Send OTP via email
                var emailService = HttpContext.RequestServices.GetService<IEmailService>();
                var user = await _context.UserAccounts1.FirstOrDefaultAsync(u => u.UserId.ToString() == userId);

                if (user == null)
                {
                    return Json(new { success = false, message = "User not found." });
                }

                if (string.IsNullOrEmpty(user.Email))
                {
                    return Json(new { success = false, message = "No email address associated with this account." });
                }

                //var emailSent = await emailService.SendOtpAsync(user.Email, user.UserName, otp, 5);
                var emailSent = await emailService.SendLoanDisbursementVerificationCodeAsync( user.Email, user.UserName, otp);

                if (emailSent)
                {
                    var remainingSeconds = _otpService.GetRemainingSeconds(userId);
                    _logger.LogInformation($"ResendOtp: RemainingSeconds={remainingSeconds}");

                    return Json(new
                    {
                        success = true,
                        message = "New OTP has been sent to your email.",
                        expiry = resendOtpExpiry,
                        remainingSeconds = remainingSeconds
                    });
                }
                else
                {
                    return Json(new
                    {
                        success = false,
                        message = "Failed to send OTP. Please try again or contact administrator."
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error resending OTP for user {userId}");
                return Json(new { success = false, message = "An error occurred. Please try again." });
            }
        }

    }
}
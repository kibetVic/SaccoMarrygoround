using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;
using SACCOBlockChainSystem.Models;
using SmtpClient = MailKit.Net.Smtp.SmtpClient;
using AuthenticationException = MailKit.Security.AuthenticationException;

namespace SACCOBlockChainSystem.Services
{
    public interface IEmailService
    {
        Task<bool> SendEmail(EmailSetting settings, string toEmail, string subject, string body);
        Task<bool> SendVerificationCodeAsync(string email, string username, string code);
        Task<bool> SendMemberVerificationCodeAsync(string email, string username, string code);
        Task<bool> SendLoanDisbursementVerificationCodeAsync(string email, string username, string code);
        Task<bool> SendEmailAsync(string to, string subject, string body);
        Task<bool> SendEmailAsync(string to, string subject, string body, bool isHtml);
        Task<bool> SendOtpAsync(string email, string username, string otp, int expiryMinutes = 5);
        Task<bool> SendPasswordResetCodeAsync(string toEmail, string userName, string code);
        Task<bool> SendUserInviteAsync(string toEmail, string companyName, string role, string inviteUrl, DateTime expiresAt);

        Task<bool> SendGuarantorAssignedEmailAsync(string toEmail,string guarantorName,string borrowerName,string borrowerMemberNo,
            string loanNo,decimal guaranteedAmount,decimal loanAmount,string companyName,string branchOrSaccoName = null);

        Task<bool> SendGuarantorAmountUpdatedEmailAsync(
        string toEmail,
        string guarantorName,
        string borrowerName,
        string borrowerMemberNo,
        string loanNo,
        decimal oldAmount,
        decimal newAmount,
        decimal loanAmount,
        string companyName,
        string branchOrSaccoName = null);

        Task<bool> SendLoanApprovedEmailAsync(
         string toEmail,
         string borrowerName,
         string loanNo,
         string loanTypeName,
         decimal approvedAmount,
         decimal interestRate,
         int repayPeriod,
         decimal monthlyRepayment,
         decimal totalInterest,
         decimal totalRepayable,
         decimal totalMemberGuarantee,
         decimal totalCollateralGuarantee,
         string appraisedBy,
         string appraisalNotes,
         string companyName,
         string? appraisalFileUrl = null,
         string? saccoName = null);

    }

    public class EmailService : IEmailService
    {
        private readonly IConfiguration _configuration;
        private readonly ILogger<EmailService> _logger;

        public EmailService(IConfiguration configuration, ILogger<EmailService> logger)
        {
            _configuration = configuration;
            _logger = logger;
        }

        // ============================================================
        // Build EmailSetting from appsettings.json
        // ============================================================
        private EmailSetting LoadSettingsFromConfig()
        {
            return new EmailSetting
            {
                EmailAddress = _configuration["EmailSettings:FromEmail"] ?? "amtechalerts@amtechreeds.com",
                EmailName = _configuration["EmailSettings:FromName"] ?? "Amtech Alerts",
                SendingHost = _configuration["EmailSettings:SmtpServer"] ?? "mail.amtechreeds.com",
                SendingPort = int.Parse(_configuration["EmailSettings:SmtpPort"] ?? "465"),
                UserName = _configuration["EmailSettings:Username"] ?? "",
                Password = _configuration["EmailSettings:Password"] ?? "",
                SendingEncryption = null,   // port-driven below; can override with "ssl"/"tls"
                IsOAuth = false,
                AccessToken = null
            };
        }

        // ============================================================
        // MAIN SEND METHOD — used by everything else
        // ============================================================
        public async Task<bool> SendEmail(EmailSetting settings, string toEmail, string subject, string body)
        {
            if (settings == null)
            {
                _logger.LogError("SendEmail: settings is null.");
                return false;
            }

            if (string.IsNullOrWhiteSpace(settings.SendingHost) ||
                string.IsNullOrWhiteSpace(settings.UserName) ||
                string.IsNullOrWhiteSpace(toEmail))
            {
                _logger.LogWarning("SendEmail: incomplete settings. Host={Host}, User={User}, To={To}",
                    settings.SendingHost, settings.UserName, toEmail);
                return false;
            }

            try
            {
                // 1. Build the message
                var message = new MimeMessage();

                message.From.Add(new MailboxAddress(
                    settings.EmailName ?? "System Support",
                    settings.EmailAddress));
                message.To.Add(MailboxAddress.Parse(toEmail));
                message.Subject = subject;

                // Ensure Message-Id domain matches sender domain (helps Gmail spam scoring)
                var domain = settings.EmailAddress?.Split('@').LastOrDefault() ?? "localhost";
                message.MessageId = MimeKit.Utils.MimeUtils.GenerateMessageId(domain);

                // Send BOTH plain text and HTML — improves deliverability
                var bodyBuilder = new BodyBuilder
                {
                    HtmlBody = body,
                    TextBody = StripHtml(body)
                };
                message.Body = bodyBuilder.ToMessageBody();

                // 2. Create client
                using var client = new SmtpClient
                {
                    Timeout = 20000 // 20 seconds
                };

                // ⚠️ DO NOT disable certificate validation in production.
                // Only enable the block below if you have a self-signed cert on a known host
                // AND validate by thumbprint.
                //
                // client.ServerCertificateValidationCallback = (s, c, h, e) => true;
                // client.CheckCertificateRevocation = false;

                // 3. Choose encryption based on port (more reliable than string matching)
                SecureSocketOptions socketOption = settings.SendingPort switch
                {
                    465 => SecureSocketOptions.SslOnConnect,   // implicit TLS
                    587 => SecureSocketOptions.StartTls,       // STARTTLS
                    _ => settings.SendingEncryption?.ToLower() switch
                    {
                        "ssl" => SecureSocketOptions.SslOnConnect,
                        "tls" => SecureSocketOptions.StartTls,
                        "starttls" => SecureSocketOptions.StartTls,
                        _ => SecureSocketOptions.Auto
                    }
                };

                _logger.LogInformation("Connecting to {Host}:{Port} using {Option}",
                    settings.SendingHost, settings.SendingPort, socketOption);

                // 4. Connect
                await client.ConnectAsync(settings.SendingHost, settings.SendingPort, socketOption);

                // 5. Authenticate
                if (settings.IsOAuth)
                {
                    var oauth2 = new SaslMechanismOAuth2(settings.UserName, settings.AccessToken);
                    await client.AuthenticateAsync(oauth2);
                }
                else
                {
                    // Remove XOAUTH2 so LOGIN/PLAIN is used
                    client.AuthenticationMechanisms.Remove("XOAUTH2");
                    await client.AuthenticateAsync(settings.UserName, settings.Password);
                }

                // 6. Send
                var response = await client.SendAsync(message);

                // 7. Disconnect
                await client.DisconnectAsync(true);

                _logger.LogInformation(
                    "Email accepted by server for {To}. SMTP response: {Response}",
                    toEmail, response);
                return true;
            }
            catch (AuthenticationException ex)
            {
                _logger.LogError(ex,
                    "SMTP authentication failed for {User} on {Host}:{Port}. Check username/password.",
                    settings.UserName, settings.SendingHost, settings.SendingPort);
                return false;
            }
            catch (SmtpCommandException ex)
            {
                _logger.LogError(ex,
                    "SMTP command error. StatusCode={StatusCode}, ErrorCode={ErrorCode}, Message={Message}",
                    ex.StatusCode, ex.ErrorCode, ex.Message);
                return false;
            }
            catch (SmtpProtocolException ex)
            {
                _logger.LogError(ex,
                    "SMTP protocol error (TLS/SSL handshake likely failed) for {Host}:{Port}",
                    settings.SendingHost, settings.SendingPort);
                return false;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unexpected error sending email to {To}", toEmail);
                return false;
            }
        }

        // ============================================================
        // Password reset verification code
        // ============================================================
        public Task<bool> SendVerificationCodeAsync(string email, string username, string code)
        {
            var subject = "Password Reset Verification Code";
            var body = $@"
                <html>
                <body style='font-family: Arial, sans-serif;'>
                    <h2>Password Reset Request</h2>
                    <p>Dear {username},</p>
                    <p>You requested to reset your password. Please use the verification code below:</p>
                    <div style='background-color: #f0f0f0; padding: 15px; text-align: center; font-size: 24px; font-weight: bold; letter-spacing: 5px;'>
                        {code}
                    </div>
                    <p>This code will expire in <strong>10 minutes</strong>.</p>
                    <p>If you did not request this, please ignore this email.</p>
                    <hr/>
                    <p style='font-size: 12px; color: #666;'>SACCO Blockchain System</p>
                </body>
                </html>";

            return SendEmail(LoadSettingsFromConfig(), email, subject, body);
        }

        // ============================================================
        // Member pin verification code
        // ============================================================
        public Task<bool> SendMemberVerificationCodeAsync(string email, string username, string code)
        {
            var subject = "User Verification Code";
            var body = $@"
                 <html>
                 <body style='font-family: Arial, sans-serif;'>
                     <h2>User OTP Request</h2>
                     <p>Dear {username},</p>
                     <p>You requested an OTP verification. Please use the verification code below:</p>
                     <div style='background-color: #f0f0f0; padding: 15px; text-align: center; font-size: 24px; font-weight: bold; letter-spacing: 5px;'>
                         {code}
                     </div>
                     <p>This code will expire in <strong>10 minutes</strong>.</p>
                     <p>If you did not request this, please ignore this email.</p>
                     <hr/>
                     <p style='font-size: 12px; color: #666;'>SACCO Blockchain System</p>
                 </body>
                 </html>";

            return SendEmail(LoadSettingsFromConfig(), email, subject, body);
        }



        // ============================================================
        // Loan Disbursement verification code
        // ============================================================
        public Task<bool> SendLoanDisbursementVerificationCodeAsync(string email, string username, string code)
        {
            var subject = "Loan Disbursement Verification Code";
            var body = $@"
                <html>
                <body style='font-family: Arial, sans-serif;'>
                    <h2>Loan Disbursement Request</h2>
                    <p>Dear {username},</p>
                    <p>You requested a loan disbursement verification. Please use the verification code below:</p>
                    <div style='background-color: #f0f0f0; padding: 15px; text-align: center; font-size: 24px; font-weight: bold; letter-spacing: 5px;'>
                        {code}
                    </div>
                    <p>This code will expire in <strong>10 minutes</strong>.</p>
                    <p>If you did not request this, please ignore this email.</p>
                    <hr/>
                    <p style='font-size: 12px; color: #666;'>SACCO Blockchain System</p>
                </body>
                </html>";

            return SendEmail(LoadSettingsFromConfig(), email, subject, body);
        }



        // ============================================================
        // Generic email (HTML by default)
        // ============================================================
        public Task<bool> SendEmailAsync(string to, string subject, string body)
            => SendEmail(LoadSettingsFromConfig(), to, subject, body);

        // ============================================================
        // Generic email with explicit HTML/plain flag
        // ============================================================
        public Task<bool> SendEmailAsync(string to, string subject, string body, bool isHtml)
        {
            if (isHtml)
                return SendEmail(LoadSettingsFromConfig(), to, subject, body);

            var safe = System.Net.WebUtility.HtmlEncode(body).Replace("\n", "<br/>");
            var html = $"<pre style='font-family:Arial,sans-serif;'>{safe}</pre>";
            return SendEmail(LoadSettingsFromConfig(), to, subject, html);
        }

        // ============================================================
        // OTP for pending disbursement
        // ============================================================
        public Task<bool> SendOtpAsync(string email, string username, string otp, int expiryMinutes = 5)
        {
            var subject = "OTP for Pending Disbursement Access";

            var ipAddress = "Unknown";
            try
            {
                ipAddress = System.Net.Dns.GetHostEntry(System.Net.Dns.GetHostName())
                    .AddressList
                    .FirstOrDefault(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                    ?.ToString() ?? "Unknown";
            }
            catch { /* non-fatal */ }

            var body = $@"
                <html>
                <head>
                    <style>
                        body {{ font-family: Arial, sans-serif; color: #333; }}
                        .container {{ max-width: 600px; margin: 0 auto; padding: 20px; }}
                        .header {{ background-color: #1a237e; color: white; padding: 20px; text-align: center; }}
                        .content {{ padding: 20px; background-color: #f8f9fa; }}
                        .otp-box {{ background-color: #fff; padding: 20px; text-align: center; border-radius: 8px; border: 2px dashed #1a237e; margin: 20px 0; }}
                        .otp-code {{ font-size: 32px; font-weight: bold; letter-spacing: 8px; color: #1a237e; }}
                        .footer {{ text-align: center; padding: 15px; font-size: 12px; color: #666; }}
                        .warning {{ color: #d32f2f; font-weight: bold; }}
                    </style>
                </head>
                <body>
                    <div class='container'>
                        <div class='header'>
                            <h2>🔐 One-Time Password (OTP)</h2>
                        </div>
                        <div class='content'>
                            <p>Dear <strong>{username}</strong>,</p>
                            <p>You are attempting to access <strong>Pending Disbursement</strong> section.</p>
                            <p>Please use the One-Time Password below to complete your verification:</p>

                            <div class='otp-box'>
                                <div class='otp-code'>{otp}</div>
                            </div>

                            <p>This OTP is valid for <strong>{expiryMinutes} minutes</strong>.</p>
                            <p class='warning'>⚠️ This is a one-time use OTP. Do not share it with anyone.</p>

                            <hr/>
                            <p><strong>Security Information:</strong></p>
                            <ul>
                                <li>OTP expires: {DateTime.UtcNow.AddMinutes(expiryMinutes):yyyy-MM-dd HH:mm:ss} UTC</li>
                                <li>IP Address: {ipAddress}</li>
                                <li>Request Time: {DateTime.UtcNow:yyyy-MM-dd HH:mm:ss} UTC</li>
                            </ul>

                            <p>If you did not request this OTP, please ignore this email or contact support immediately.</p>
                        </div>
                        <div class='footer'>
                            <p>&copy; {DateTime.UtcNow.Year} SACCO Blockchain System. All rights reserved.</p>
                            <p>This is an automated email, please do not reply.</p>
                        </div>
                    </div>
                </body>
                </html>";

            return SendEmail(LoadSettingsFromConfig(), email, subject, body);
        }

        // ============================================================
        // Helper: strip HTML tags for the plain-text alternative
        // ============================================================
        private static string StripHtml(string html)
        {
            if (string.IsNullOrEmpty(html)) return string.Empty;
            return System.Text.RegularExpressions.Regex.Replace(html, "<.*?>", string.Empty);
        }

        public Task<bool> SendPasswordResetCodeAsync(string email, string username, string code)
        {
            var subject = "EasySacco - Password Reset Verification Code";

            var safeUser = System.Net.WebUtility.HtmlEncode(username ?? string.Empty);
            var safeEmail = System.Net.WebUtility.HtmlEncode(email ?? string.Empty);

            var body = $@"
        <html>
        <body style='font-family: Arial, sans-serif; color:#333;'>
            <div style='max-width:600px; margin:0 auto; padding:20px;'>
                <h2 style='color:#164799;'>Password Reset Request</h2>
                <p>Hello,</p>
                <p>You (or someone using your email) requested a password reset for the following account:</p>

                <table style='border-collapse: collapse; margin: 12px 0;'>
                    <tr>
                        <td style='padding: 6px 12px; background:#f1f5f9; font-weight:bold;'>Username</td>
                        <td style='padding: 6px 12px;'>{safeUser}</td>
                    </tr>
                    <tr>
                        <td style='padding: 6px 12px; background:#f1f5f9; font-weight:bold;'>Email</td>
                        <td style='padding: 6px 12px;'>{safeEmail}</td>
                    </tr>
                </table>

                <p>Use the verification code below to reset your password:</p>
                <div style='background-color:#f0f0f0; padding:15px; text-align:center;
                            font-size:24px; font-weight:bold; letter-spacing:5px;'>
                    {code}
                </div>

                <p>This code will expire in <strong>10 minutes</strong>.</p>
                <p>If you did not request this, please ignore this email.</p>

                <hr/>
                <p style='font-size:12px; color:#666;'>SACCO Blockchain System</p>
            </div>
        </body>
        </html>";

            return SendEmail(LoadSettingsFromConfig(), email, subject, body);
        }

        public Task<bool> SendUserInviteAsync(string toEmail, string companyName, string role, string inviteUrl, DateTime expiresAt)
        {
            var subject = $"You're invited to {companyName} on EasySacco MIS";

            var safeCompany = System.Net.WebUtility.HtmlEncode(companyName);
            var safeRole = System.Net.WebUtility.HtmlEncode(role);
            var safeUrl = System.Net.WebUtility.HtmlEncode(inviteUrl);

            var body = $@"
        <html>
        <body style='font-family: Arial, sans-serif; color:#333;'>
            <div style='max-width:600px; margin:0 auto; padding:20px;'>
                <h2 style='color:#164799;'>You're Invited</h2>
                <p>Hello,</p>
                <p>
                    You have been invited to join <strong>{safeCompany}</strong> on
                    EasySacco MIS as <strong>{safeRole}</strong>.
                </p>
                <p>Click the button below to set your username and password:</p>

                <p style='text-align:center; margin: 24px 0;'>
                    <a href='{safeUrl}'
                       style='display:inline-block; background:#00AEEF; color:#fff;
                              padding:12px 28px; border-radius:8px; text-decoration:none;
                              font-weight:bold;'>
                        Accept Invitation
                    </a>
                </p>

                <p style='word-break: break-all; font-size:13px; color:#475569;'>
                    Or copy this link into your browser:<br/>
                    {safeUrl}
                </p>

                <p><strong>This invitation expires:</strong> {expiresAt:dddd, dd MMM yyyy HH:mm}</p>

                <p>If you were not expecting this invite, you can safely ignore this email.</p>

                <hr/>
                <p style='font-size:12px; color:#666;'>EasySacco MIS</p>
            </div>
        </body>
        </html>";

            return SendEmail(LoadSettingsFromConfig(), toEmail, subject, body);
        }

        // ============================================================
        // Guarantor Assigned — notify the member their funds are locked
        // ============================================================
        public Task<bool> SendGuarantorAssignedEmailAsync(
            string toEmail,
            string guarantorName,
            string borrowerName,
            string borrowerMemberNo,
            string loanNo,
            decimal guaranteedAmount,
            decimal loanAmount,
            string companyName,
            string saccoName = null)
        {
            // Prefer SACCO name in the subject; fall back to company name
            var displayName = !string.IsNullOrWhiteSpace(saccoName) ? saccoName : companyName;
            var subject = $"Guarantee Notice — {displayName}";

            var safeName = System.Net.WebUtility.HtmlEncode(guarantorName ?? string.Empty);
            var safeBorrower = System.Net.WebUtility.HtmlEncode(borrowerName ?? string.Empty);
            var safeBorrowerNo = System.Net.WebUtility.HtmlEncode(borrowerMemberNo ?? string.Empty);
            var safeLoanNo = System.Net.WebUtility.HtmlEncode(loanNo ?? string.Empty);
            var safeDisplay = System.Net.WebUtility.HtmlEncode(displayName ?? "SACCO System");

            var amountFmt = guaranteedAmount.ToString("N2");
            var loanFmt = loanAmount.ToString("N2");
            var today = DateTime.Now.ToString("dddd, dd MMM yyyy HH:mm");

            var body = $@"
<html>
<body style='font-family: Arial, sans-serif; color:#333;'>
    <div style='max-width:640px; margin:0 auto; padding:20px;'>

        <div style='background:#0d6efd; color:#fff; padding:16px 20px; border-radius:6px 6px 0 0;'>
            <h2 style='margin:0;'>Guarantee Notice</h2>
        </div>

        <div style='background:#f8f9fa; padding:20px; border:1px solid #dee2e6; border-top:none; border-radius:0 0 6px 6px;'>

            <p>Dear <strong>{safeName}</strong>,</p>

            <p>
                This is to confirm that you have <strong>guaranteed a loan</strong> for a fellow member of
                <strong>{safeDisplay}</strong>.
                Your pledged amount has been locked and will remain so until the loan is fully repaid.
            </p>

            <table style='border-collapse:collapse; margin:16px 0; width:100%;'>
                <tr>
                    <td style='padding:8px 12px; background:#e9ecef; font-weight:bold; width:45%;'>Borrower</td>
                    <td style='padding:8px 12px;'>{safeBorrower} ({safeBorrowerNo})</td>
                </tr>
                <tr>
                    <td style='padding:8px 12px; background:#e9ecef; font-weight:bold;'>Loan Number</td>
                    <td style='padding:8px 12px;'>{safeLoanNo}</td>
                </tr>
                <tr>
                    <td style='padding:8px 12px; background:#e9ecef; font-weight:bold;'>Loan Amount</td>
                    <td style='padding:8px 12px;'>KES {loanFmt}</td>
                </tr>
                <tr>
                    <td style='padding:8px 12px; background:#e9ecef; font-weight:bold;'>Your Guaranteed Amount</td>
                    <td style='padding:8px 12px; color:#b02a37; font-weight:bold;'>KES {amountFmt}</td>
                </tr>
                <tr>
                    <td style='padding:8px 12px; background:#e9ecef; font-weight:bold;'>Recorded On</td>
                    <td style='padding:8px 12px;'>{today}</td>
                </tr>
            </table>

            <div style='background:#fff3cd; border-left:4px solid #ffc107; padding:12px; margin:16px 0;'>
                <strong>Important:</strong>
                The guaranteed amount of <strong>KES {amountFmt}</strong> has been
                <strong>locked</strong> against your savings/deposits.
                You will not be able to withdraw or use this amount as a guarantee for
                another loan until the borrower has fully repaid the loan above.
            </div>

            <p>
                If you believe you did not authorize this guarantee, please contact
                the SACCO office immediately.
            </p>

            <p>Thank you for supporting a fellow member.</p>

            <p style='margin-top:24px;'>
                Regards,<br/>
                <strong>{safeDisplay}</strong>
            </p>

            <hr style='border:none; border-top:1px solid #dee2e6; margin:24px 0;'/>
            <p style='font-size:12px; color:#6c757d;'>
                This is an automated notification. Please do not reply to this email.
            </p>
        </div>
    </div>
</body>
</html>";

            return SendEmail(LoadSettingsFromConfig(), toEmail, subject, body);
        }

        // ============================================================
        // Guarantor Amount Updated — notify the guarantor their
        // locked amount has changed (increase or decrease)
        // ============================================================
        public Task<bool> SendGuarantorAmountUpdatedEmailAsync(
            string toEmail,
            string guarantorName,
            string borrowerName,
            string borrowerMemberNo,
            string loanNo,
            decimal oldAmount,
            decimal newAmount,
            decimal loanAmount,
            string companyName,
            string saccoName = null)
        {
            var displayName = !string.IsNullOrWhiteSpace(saccoName) ? saccoName : companyName;
            var subject = $"Guarantee Updated — {displayName}";

            var safeName = System.Net.WebUtility.HtmlEncode(guarantorName ?? string.Empty);
            var safeBorrower = System.Net.WebUtility.HtmlEncode(borrowerName ?? string.Empty);
            var safeBorrowerNo = System.Net.WebUtility.HtmlEncode(borrowerMemberNo ?? string.Empty);
            var safeLoanNo = System.Net.WebUtility.HtmlEncode(loanNo ?? string.Empty);
            var safeDisplay = System.Net.WebUtility.HtmlEncode(displayName ?? "SACCO System");

            var oldFmt = oldAmount.ToString("N2");
            var newFmt = newAmount.ToString("N2");
            var diff = newAmount - oldAmount;
            var diffFmt = Math.Abs(diff).ToString("N2");
            var loanFmt = loanAmount.ToString("N2");
            var today = DateTime.Now.ToString("dddd, dd MMM yyyy HH:mm");

            bool isIncrease = diff > 0;

            string actionLabel = isIncrease ? "Increased" : "Reduced";
            string actionColour = isIncrease ? "#dc3545" : "#198754";
            string actionIcon = isIncrease ? "&#9650;" : "&#9660;";
            string diffPrefix = isIncrease ? "+" : "-";

            var body = $@"
<html>
<body style='font-family: Arial, sans-serif; color:#333;'>
    <div style='max-width:640px; margin:0 auto; padding:20px;'>

        <div style='background:{actionColour}; color:#fff; padding:16px 20px; border-radius:6px 6px 0 0;'>
            <h2 style='margin:0;'>{actionIcon} Guarantee Amount {actionLabel}</h2>
        </div>

        <div style='background:#f8f9fa; padding:20px; border:1px solid #dee2e6; border-top:none; border-radius:0 0 6px 6px;'>

            <p>Dear <strong>{safeName}</strong>,</p>

            <p>
                This is to notify you that the amount you have guaranteed on loan
                <strong>{safeLoanNo}</strong> at <strong>{safeDisplay}</strong>
                has been <strong>{actionLabel.ToLower()}</strong>.
            </p>

            <table style='border-collapse:collapse; margin:16px 0; width:100%;'>
                <tr>
                    <td style='padding:8px 12px; background:#e9ecef; font-weight:bold; width:45%;'>Borrower</td>
                    <td style='padding:8px 12px;'>{safeBorrower} ({safeBorrowerNo})</td>
                </tr>
                <tr>
                    <td style='padding:8px 12px; background:#e9ecef; font-weight:bold;'>Loan Number</td>
                    <td style='padding:8px 12px;'>{safeLoanNo}</td>
                </tr>
                <tr>
                    <td style='padding:8px 12px; background:#e9ecef; font-weight:bold;'>Loan Amount</td>
                    <td style='padding:8px 12px;'>KES {loanFmt}</td>
                </tr>
                <tr>
                    <td style='padding:8px 12px; background:#e9ecef; font-weight:bold;'>Previous Guaranteed Amount</td>
                    <td style='padding:8px 12px;'>KES {oldFmt}</td>
                </tr>
                <tr>
                    <td style='padding:8px 12px; background:#e9ecef; font-weight:bold;'>New Guaranteed Amount</td>
                    <td style='padding:8px 12px; color:{actionColour}; font-weight:bold;'>KES {newFmt}</td>
                </tr>
                <tr>
                    <td style='padding:8px 12px; background:#e9ecef; font-weight:bold;'>Change</td>
                    <td style='padding:8px 12px; color:{actionColour}; font-weight:bold;'>{diffPrefix} KES {diffFmt}</td>
                </tr>
                <tr>
                    <td style='padding:8px 12px; background:#e9ecef; font-weight:bold;'>Updated On</td>
                    <td style='padding:8px 12px;'>{today}</td>
                </tr>
            </table>

            <div style='background:#fff3cd; border-left:4px solid #ffc107; padding:12px; margin:16px 0;'>
                <strong>Updated Lock Notice:</strong>
                {(isIncrease
                            ? $"An additional <strong>KES {diffFmt}</strong> has been <strong>locked</strong> against your savings/deposits."
                            : $"<strong>KES {diffFmt}</strong> has been <strong>released</strong> back to your available balance.")}
                Your current locked guarantee on this loan is <strong>KES {newFmt}</strong>,
                and it will remain locked until the borrower has fully repaid the loan.
            </div>

            <p>
                If you believe you did not authorize this change, please contact
                the SACCO office immediately.
            </p>

            <p style='margin-top:24px;'>
                Regards,<br/>
                <strong>{safeDisplay}</strong>
            </p>

            <hr style='border:none; border-top:1px solid #dee2e6; margin:24px 0;'/>
            <p style='font-size:12px; color:#6c757d;'>
                This is an automated notification. Please do not reply to this email.
            </p>
        </div>
    </div>
</body>
</html>";

            return SendEmail(LoadSettingsFromConfig(), toEmail, subject, body);
        }

        // ============================================================
        // Loan Approved — notify the borrower their loan was approved
        // ============================================================
        public Task<bool> SendLoanApprovedEmailAsync(
            string toEmail,
            string borrowerName,
            string loanNo,
            string loanTypeName,
            decimal approvedAmount,
            decimal interestRate,
            int repayPeriod,
            decimal monthlyRepayment,
            decimal totalInterest,
            decimal totalRepayable,
            decimal totalMemberGuarantee,
            decimal totalCollateralGuarantee,
            string appraisedBy,
            string appraisalNotes,
            string companyName,
            string? appraisalFileUrl = null,
            string? saccoName = null)
        {
            // Prefer SACCO name; fall back to company name
            var displayName = !string.IsNullOrWhiteSpace(saccoName) ? saccoName : companyName;
            var subject = $"Loan Approved — {loanNo} — {displayName}";

            var safeBorrower = System.Net.WebUtility.HtmlEncode(borrowerName ?? string.Empty);
            var safeLoanNo = System.Net.WebUtility.HtmlEncode(loanNo ?? string.Empty);
            var safeLoanType = System.Net.WebUtility.HtmlEncode(loanTypeName ?? string.Empty);
            var safeDisplay = System.Net.WebUtility.HtmlEncode(displayName ?? "SACCO System");
            var safeOfficer = System.Net.WebUtility.HtmlEncode(appraisedBy ?? "SACCO Officer");
            var safeNotes = System.Net.WebUtility.HtmlEncode(appraisalNotes ?? string.Empty);

            var totalGuarantee = totalMemberGuarantee + totalCollateralGuarantee;

            var today = DateTime.Now.ToString("dddd, dd MMM yyyy HH:mm");

            var fileLink = !string.IsNullOrWhiteSpace(appraisalFileUrl)
                ? $"<a href='{appraisalFileUrl}' target='_blank'>View Appraisal Form</a>"
                : "&mdash;";

            var body = $@"
<html>
<body style='font-family: Arial, sans-serif; color:#333;'>
    <div style='max-width:680px; margin:0 auto; padding:20px;'>

        <div style='background:#198754; color:#fff; padding:16px 20px; border-radius:6px 6px 0 0;'>
            <h2 style='margin:0;'>&#10004; Loan Approved</h2>
        </div>

        <div style='background:#f8f9fa; padding:20px; border:1px solid #dee2e6; border-top:none; border-radius:0 0 6px 6px;'>

            <p>Dear <strong>{safeBorrower}</strong>,</p>

            <p>
                We are pleased to inform you that your loan application
                <strong>{safeLoanNo}</strong> at <strong>{safeDisplay}</strong>
                has been <strong>approved</strong>.
            </p>

            <h3 style='margin-top:24px;'>Loan Details</h3>
            <table style='border-collapse:collapse; margin:16px 0; width:100%;'>
                <tr>
                    <td style='padding:8px 12px; background:#e9ecef; font-weight:bold; width:45%;'>Loan Number</td>
                    <td style='padding:8px 12px;'>{safeLoanNo}</td>
                </tr>
                <tr>
                    <td style='padding:8px 12px; background:#e9ecef; font-weight:bold;'>Loan Type</td>
                    <td style='padding:8px 12px;'>{safeLoanType}</td>
                </tr>
                <tr>
                    <td style='padding:8px 12px; background:#e9ecef; font-weight:bold;'>Approved Amount</td>
                    <td style='padding:8px 12px; color:#198754; font-weight:bold;'>KES {approvedAmount:N2}</td>
                </tr>
                <tr>
                    <td style='padding:8px 12px; background:#e9ecef; font-weight:bold;'>Interest Rate</td>
                    <td style='padding:8px 12px;'>{interestRate:0.##}% p.a.</td>
                </tr>
                <tr>
                    <td style='padding:8px 12px; background:#e9ecef; font-weight:bold;'>Repayment Period</td>
                    <td style='padding:8px 12px;'>{repayPeriod} months</td>
                </tr>
                <tr>
                    <td style='padding:8px 12px; background:#e9ecef; font-weight:bold;'>Member Guarantee</td>
                    <td style='padding:8px 12px;'>KES {totalMemberGuarantee:N2}</td>
                </tr>
                <tr>
                    <td style='padding:8px 12px; background:#e9ecef; font-weight:bold;'>Collateral Guarantee</td>
                    <td style='padding:8px 12px;'>KES {totalCollateralGuarantee:N2}</td>
                </tr>
                <tr>
                    <td style='padding:8px 12px; background:#e9ecef; font-weight:bold;'>Total Guarantee</td>
                    <td style='padding:8px 12px;'>KES {totalGuarantee:N2}</td>
                </tr>
                <tr>
                    <td style='padding:8px 12px; background:#e9ecef; font-weight:bold;'>Appraisal Date</td>
                    <td style='padding:8px 12px;'>{today}</td>
                </tr>
            </table>

            {(string.IsNullOrWhiteSpace(safeNotes) ? "" : $@"
            <div style='background:#e7f1ff; border-left:4px solid #0d6efd; padding:12px; margin:16px 0;'>
                <strong>Appraisal Notes:</strong><br/>{safeNotes}
            </div>")}

            <div style='background:#d1e7dd; border-left:4px solid #198754; padding:12px; margin:16px 0;'>
                <strong>Next Steps:</strong>
                Your loan will now proceed to endorsement and disbursement.
                Please contact the SACCO office if you have any questions.
            </div>

            <p style='margin-top:24px;'>
                Regards,<br/>
                <strong>{safeDisplay}</strong>
            </p>

            <hr style='border:none; border-top:1px solid #dee2e6; margin:24px 0;'/>
            <p style='font-size:12px; color:#6c757d;'>
                This is an automated notification. Please do not reply to this email.
            </p>
        </div>
    </div>
</body>
</html>";

            return SendEmail(LoadSettingsFromConfig(), toEmail, subject, body);
        }
    }
}
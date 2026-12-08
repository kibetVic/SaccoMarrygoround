using System.ComponentModel.DataAnnotations;

namespace SACCOBlockChainSystem.Models.ViewModels
{
    public class ForgotPasswordVm
    {
        [Required(ErrorMessage = "Email address is required")]
        [EmailAddress(ErrorMessage = "Please enter a valid email address")]
        [Display(Name = "Email Address")]
        public string Email { get; set; } = null!;
    }

    public class VerifyCodeVm
    {
        // Carries the email through the reset flow
        [Required]
        [EmailAddress]
        public string Email { get; set; } = null!;

        // Resolved username — filled by the server after email lookup,
        // also sent to the user in the OTP email so they know which
        // account they're resetting.
        public string? Username { get; set; }

        [Required(ErrorMessage = "Verification code is required")]
        [StringLength(6, MinimumLength = 6, ErrorMessage = "Code must be 6 digits")]
        [Display(Name = "Verification Code")]
        public string Code { get; set; } = null!;
        public string? SetPin { get; set; }
    }
    public class ResetPasswordVm
    {
        // Carries the email through the reset flow
        [Required]
        [EmailAddress]
        public string Email { get; set; } = null!;

        // Resolved username — for display only, set by server
        public string? Username { get; set; }

        [Required(ErrorMessage = "New password is required")]
        [StringLength(100, MinimumLength = 6, ErrorMessage = "Password must be at least 6 characters")]
        [DataType(DataType.Password)]
        [Display(Name = "New Password")]
        public string NewPassword { get; set; } = null!;

        [Required(ErrorMessage = "Please confirm your password")]
        [DataType(DataType.Password)]
        [Compare("NewPassword", ErrorMessage = "Passwords do not match")]
        [Display(Name = "Confirm Password")]
        public string ConfirmPassword { get; set; } = null!;
    }
}
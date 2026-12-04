using System.IO;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Text;
using MailKit;
using MailKit.Net.Smtp;
using MimeKit;
using MimeKit.Text;
using NetworkMonitor.Objects;
using NetworkMonitor.Utils;
using NetworkMonitor.Utils.Helpers;
using Microsoft.Extensions.Logging;
using System.Text.RegularExpressions;

namespace NetworkMonitor.Alert.Services;

public interface IEmailProcessor
{
    bool SendTrustPilot { get; set; }

    Task<ResultObj> SendAlert(AlertMessage alertMessage);
    Task<ResultObj> SendHostReport(HostReportObj hostReport);
    Task<ResultObj> SendGenericEmail(GenericEmailObj emailObj);
    Task<List<ResultObj>> UserHostExpire(List<GenericEmailObj> emailObjs);
    Task<List<ResultObj>> UserProcessorExpire(List<GenericEmailObj> emailObjs);
    Task<List<ResultObj>> UpgradeAccounts(List<GenericEmailObj> emailObjs);
    bool VerifyEmail(UserInfo userInfo, IAlertable monitorStatusAlert);
}
public class EmailProcessor : IEmailProcessor
{
    private string _emailEncryptKey;
    private string _systemEmail;
    private string _systemPassword;
    private string _systemUser;
    private string _trustPilotReviewEmail;
    private string _mailServer;
    private int _mailServerPort;
    private bool _mailServerUseSSL;
    private SystemUrl _thisSystemUrl;
    private string _publicIPAddress;
    private SpamFilter _spamFilter;
    private ILogger _logger;
    private bool _disableEmailAlert;
    private bool _sendTrustPilot;
    private string _emailSendServerName;

    public bool SendTrustPilot { get => _sendTrustPilot; set => _sendTrustPilot = value; }

    public EmailProcessor(SystemParams systemParams, ILogger logger, bool disableEmailAlert)
    {
        _disableEmailAlert = disableEmailAlert;
        _emailEncryptKey = systemParams.EmailEncryptKey;
        _systemEmail = systemParams.SystemEmail!;
        _systemUser = systemParams.SystemUser!;
        _systemPassword = systemParams.SystemPassword!;
        _mailServer = systemParams.MailServer!;
        _mailServerPort = systemParams.MailServerPort;
        _mailServerUseSSL = systemParams.MailServerUseSSL;
        _trustPilotReviewEmail = systemParams.TrustPilotReviewEmail!;
        _thisSystemUrl = systemParams.ThisSystemUrl;
        _publicIPAddress = systemParams.PublicIPAddress!;
        _emailSendServerName = systemParams.EmailSendServerName!;
        _sendTrustPilot = systemParams.SendTrustPilot;
        _spamFilter = new SpamFilter(logger);
        _logger = logger;
    }



    public string PopulateTemplate(string template, Dictionary<string, string> contentMap)
    {
        foreach (var item in contentMap)
        {
            template = template.Replace($"{{{item.Key}}}", item.Value);
        }
        return template;
    }

    public async Task<ResultObj> SendAlert(AlertMessage alertMessage)
    {
        ResultObj result = new ResultObj();
        if (_disableEmailAlert)
        {
            result.Success = false;
            result.Message += " Error : Emails are disabled in appsettings.json (DisableEmailAlert=true) . ";
            return result;
        }

        var urls = GetUrls(alertMessage.UserInfo);
        if (!urls.Success) return new ResultObj() { Success = false, Message = urls.Message };
        if (alertMessage.VerifyLink)
        {
            result = _spamFilter.IsVerifyLimit(alertMessage.UserInfo!.UserID!);
            if (!result.Success)
            {
                return result;
            }
            alertMessage.Message += "\n\nPlease click on this link to verify your email " + urls.VerifyUrl;
        }
        alertMessage.Message += "\n\nThis message was sent by the network monitor service running at " + AppConstants.FrontendUrl + " . Email service ip @" + _publicIPAddress.ToString() + "\n\n To unsubscribe from receiving these messages, please click this link " + urls.UnsubscribeUrl + "\n\n To re-subscribe to receiving these messages, please click this link " + urls.ResubscribeUrl;
        string emailFrom = _systemEmail;
        string systemPassword = _systemPassword;
        string systemUser = _systemUser;
        int mailServerPort = _mailServerPort;
        bool mailServerUseSSL = _mailServerUseSSL;
        try
        {
            MimeMessage message = new MimeMessage();
            message.Headers.Add("List-Unsubscribe", "<" + urls.UnsubscribeUrl + ">, <mailto:" + emailFrom + "?subject=unsubscribe>");
            message.Headers.Add("List-Unsubscribe-Post", "List-Unsubscribe=One-Click");

            MailboxAddress from = new MailboxAddress("Quantum Network Monitor",
            emailFrom);
            message.From.Add(from);
            if (alertMessage.SendTrustPilot)
            {
                MailboxAddress bcc = new MailboxAddress("Trust Pilot",
         _trustPilotReviewEmail);
                message.Bcc.Add(bcc);
            }
            MailboxAddress to = new MailboxAddress(alertMessage.Name,
            alertMessage.EmailTo);
            message.To.Add(to);
            //message.Subject = "Network Monitor Alert : Host Down";
            message.Subject = alertMessage.Subject;
            BodyBuilder bodyBuilder = new BodyBuilder();
            bodyBuilder.TextBody = alertMessage.Message;
            //bodyBuilder.Attachments.Add(_env.WebRootPath + "\\file.png");
            message.Body = bodyBuilder.ToMessageBody();
            SmtpClient client = new SmtpClient();
            client.LocalDomain = "mahadeva.co.uk";
            client.ServerCertificateValidationCallback = (mysender, certificate, chain, sslPolicyErrors) => { return true; };
            client.CheckCertificateRevocation = false;
            if (mailServerUseSSL)
            {
                await client.ConnectAsync(_mailServer, mailServerPort, true);
            }
            else
            {
                await client.ConnectAsync(_mailServer, mailServerPort, MailKit.Security.SecureSocketOptions.StartTls);
            }
            client.Authenticate(systemUser, systemPassword);
            client.Send(message);
            client.Disconnect(true);
            client.Dispose();
            result.Message = "Email with subject " + alertMessage.Subject + " sent ok";
            result.Success = true;
            _spamFilter.UpdateAlertSentList(alertMessage);
            _logger.LogInformation(result.Message);
        }
        catch (Exception e)
        {
            result.Message = "Email with subject " + alertMessage.Subject + " failed to send . Error was :" + e.Message.ToString().ToString();
            result.Success = false;
            _logger.LogError(result.Message);
        }
        return result;
    }


    private EmailUrls GetUrls(UserInfo userInfo)
    {
        EmailUrls result = new();
        if (userInfo == null)
        {
            result.Success = false;
            result.Message = $" Warning  : UserInfo is null";
            return result;
        }
        if (userInfo.DisableEmail)
        {
            result.Success = false;
            result.Message = $" Warning  : User has disabled email {userInfo.UserID} {userInfo.Email}.";
            return result;
        }
        if (string.IsNullOrEmpty(userInfo.Email))
        {
            result.Success = false;
            result.Message = $" Warning  : User has missing email {userInfo.UserID} ";
            return result;
        }
        if (string.IsNullOrEmpty(userInfo.UserID))
        {
            result.Success = false;
            result.Message = $" Warning  : User has missing UserID ";
            return result;
        }
        if (userInfo.LoadServer == null) userInfo.LoadServer = new();
        if (userInfo.LoadServer.Url == null) userInfo.LoadServer.Url = _emailSendServerName;


        string encryptEmailAddressStr = EncryptHelper.EncryptStrUrlCoded(_emailEncryptKey, userInfo.Email);
        string encryptUserID = EncryptHelper.EncryptStrUrlCoded(_emailEncryptKey, userInfo.UserID);
        string subscribeUrl = userInfo.LoadServer.Url + "/email/unsubscribe?email=" + encryptEmailAddressStr + "&userid=" + encryptUserID;
        string resubscribeUrl = subscribeUrl + "&subscribe=true";
        string unsubscribeUrl = subscribeUrl + "&subscribe=false";
        string verifyUrl = userInfo.LoadServer.Url + "/email/verifyemail?email=" + encryptEmailAddressStr + "&userid=" + encryptUserID;

        return new EmailUrls(resubscribeUrl, unsubscribeUrl, encryptEmailAddressStr, encryptUserID, verifyUrl, true, "");
    }

    private static int GetGenericEmailDelayMs()
    {
        var raw = Environment.GetEnvironmentVariable("GENERIC_EMAIL_DELAY_MS");
        if (int.TryParse(raw, out var ms) && ms >= 0)
        {
            return ms;
        }
        return 5000;
    }

    private async Task<ResultObj> SendTemplate(string userId, string email, string subject, string body, EmailUrls urls, bool isBodyHtml = true)
    {
        ResultObj result = new ResultObj();
        string systemPassword = _systemPassword;
        string systemUser = _systemUser;
        int mailServerPort = _mailServerPort;
        bool mailServerUseSSL = _mailServerUseSSL;

        if (_disableEmailAlert)
        {
            result.Success = false;
            result.Message += " Error : Emails are disabled in appsettings.json (DisableEmailAlert=true) . ";
            return result;
        }
        try
        {
            var message = CreateMimeMessage(email, subject, body, urls, isBodyHtml);
            using (var client = new SmtpClient())
            {
                client.LocalDomain = "mahadeva.co.uk";
                client.ServerCertificateValidationCallback = (sender, certificate, chain, sslPolicyErrors) => true;
                client.CheckCertificateRevocation = false;

                if (mailServerUseSSL)
                {
                    await client.ConnectAsync(_mailServer, mailServerPort, true);
                }
                else
                {
                    await client.ConnectAsync(_mailServer, mailServerPort, MailKit.Security.SecureSocketOptions.StartTls);
                }

                client.Authenticate(systemUser, systemPassword);
                await client.SendAsync(message);
                await client.DisconnectAsync(true);
            }

            result.Message = "Email sent successfully to " + email;
            result.Success = true;
        }
        catch (Exception e)
        {
            result.Message = "Failed to send email to " + email + ". Error: " + e.Message;
            result.Success = false;
        }

        return result;
    }

    internal MimeMessage CreateMimeMessage(string email, string subject, string body, EmailUrls urls, bool isBodyHtml)
    {
        var message = new MimeMessage();
        message.Headers.Add("List-Unsubscribe", "<" + urls.UnsubscribeUrl + ">, <mailto:" + _systemEmail + "?subject=unsubscribe>");
        message.Headers.Add("List-Unsubscribe-Post", "List-Unsubscribe=One-Click");
        message.From.Add(new MailboxAddress("Quantum Network Monitor", _systemEmail));
        message.To.Add(new MailboxAddress("", email));
        message.Subject = subject;

        var messageBody = new TextPart(isBodyHtml ? TextFormat.Html : TextFormat.Plain)
        {
            Text = body,
            ContentTransferEncoding = ContentEncoding.Base64
        };
        messageBody.ContentType.Charset = Encoding.UTF8.WebName;
        message.Body = messageBody;
        return message;
    }

    public async Task<ResultObj> SendHostReport(HostReportObj hostReport)
    {
        var result = new ResultObj();
        var report = hostReport.Report;
        var user = hostReport.UserInfo;
        var headerImageUrl = BuildUrl(hostReport);
        string? template = null;
        if (_disableEmailAlert)
        {
            result.Success = false;
            result.Message += " Error : Emails are disabled in appsettings.json (DisableEmailAlert=true) . ";
            return result;
        }
        try
        {
            template = File.ReadAllText("./templates/user-message-template.html");
        }
        catch (Exception e)
        {

            result.Success = false;
            result.Message = $" Error : Could not open file /templates/user-message-template.html : Error was : {e.Message} .";
            return result;
        }
        if (template == null)
        {
            result.Success = false;
            result.Message = " Error : file ./templates/user-message-template.html returns null .";
            return result;
        }

        var urls = GetUrls(user);
        if (!urls.Success)
        {
            result.Success = false;
            result.Message = urls.Message;
            return result;
        }
        var contentMap = new Dictionary<string, string>
            {
                { "EmailTitle", "Weekly Quantum Network Monitor Host Report" },
                 { "HeaderImageUrl",  headerImageUrl}, // Assuming this is your logo URL
                { "HeaderImageAlt", "Quantum Network Monitor Logo" },
              { "MainHeading", "Quantum Network Monitor Host Report" },
                  { "ButtonUrl", $"{AppConstants.FrontendUrl}/dashboard" },
                 { "ButtonText", "Login and View My Hosts" },
                  { "CurrentYear", DateTime.Now.Year.ToString() },
                { "MainContent", report },
                                  { "UnsubscribeUrl", urls.UnsubscribeUrl }
                // Add other key-value pairs as needed based on your template
            };




        var populatedTemplate = PopulateTemplate(template, contentMap);

        result = await SendTemplate(user.UserID!, user.Email!, contentMap["EmailTitle"], populatedTemplate, urls);
        return result;
    }

    public async Task<ResultObj> SendGenericEmail(GenericEmailObj emailObj)
    {
        var result = new ResultObj();

        string? template = null;
        if (_disableEmailAlert)
        {
            result.Success = false;
            result.Message += " Error : Emails are disabled in appsettings.json (DisableEmailAlert=true) . ";
            return result;
        }
        try
        {
            var templateName = string.IsNullOrWhiteSpace(emailObj.TemplateName)
                ? "user-message-template.html"
                : Path.GetFileName(emailObj.TemplateName);
            if (!templateName.EndsWith(".html", StringComparison.OrdinalIgnoreCase))
            {
                templateName = "user-message-template.html";
            }
            template = File.ReadAllText(Path.Combine("./templates", templateName));
        }
        catch (Exception e)
        {
            result.Success = false;
            result.Message = $"Error: Could not open file /templates/user-message-template.html: {e.Message}";
            return result;
        }

        if (template == null)
        {
            result.Success = false;
            result.Message = "Error: file ./templates/user-message-template.html returns null.";
            return result;
        }
        var urls = GetUrls(emailObj.UserInfo);
        if (!urls.Success)
        {
            result.Success = false;
            result.Message = urls.Message;
            return result;
        }
        var contentMap = new Dictionary<string, string>
    {
        { "EmailTitle", emailObj.EmailTitle },
        { "HeaderImageUrl", BuildUrl(emailObj as IGenericEmailObj)},
        { "HeaderImageAlt", emailObj.HeaderImageAlt },
        { "MainHeading", emailObj.MainHeading },
        { "MainContent", emailObj.MainContent },
        { "ButtonUrl", emailObj.ButtonUrl },
        { "ButtonText", emailObj.ButtonText},
        { "CurrentYear", emailObj.CurrentYear },
        { "UnsubscribeUrl", urls.UnsubscribeUrl }
    };

        var populatedTemplate = PopulateTemplate(template, contentMap);

        // Keep bulk sends within a provider-friendly rate. The consumer handles
        // one message at a time, so this paces the SMTP connection itself.
        var delayMs = GetGenericEmailDelayMs();
        if (delayMs > 0)
        {
            await Task.Delay(delayMs);
        }

        result = await SendTemplate(emailObj.UserInfo!.UserID!, emailObj.UserInfo!.Email!, emailObj.EmailTitle, populatedTemplate, urls);
        return result;
    }

    public async Task<List<ResultObj>> UserHostExpire(List<GenericEmailObj> emailObjs)
    {
        var results = new List<ResultObj>();
        var result = new ResultObj();
        string? template = null;
        if (_disableEmailAlert)
        {
            result.Success = false;
            result.Message += " Error : Emails are disabled in appsettings.json (DisableEmailAlert=true) . ";
            results.Add(result);
            return results;
        }
        try
        {
            template = File.ReadAllText("./templates/user-message-template.html");
        }
        catch (Exception e)
        {

            result.Success = false;
            result.Message = $" Error : Could not open file /templates/user-message-template.html : Error was : {e.Message} .";
            results.Add(result);
            return results;
        }
        if (template == null)
        {
            result.Success = false;
            result.Message = " Error : file ./templates/user-message-template.html returns null .";
            results.Add(result);
            return results;
        }

        foreach (var emailObj in emailObjs)
        {
            var urls = GetUrls(emailObj.UserInfo);
            if (!urls.Success)
            {
                result = new ResultObj();
                result.Success = false;
                result.Message = urls.Message;
                results.Add(result);
            }

            else
            {
                var contentMap = new Dictionary<string, string>
                    {
                 { "EmailTitle", "Action Required: Your Quantum Network Monitor Account"},
                { "HeaderImageUrl",  BuildUrl(emailObj as IGenericEmailObj)},
                { "HeaderImageAlt", emailObj.HeaderImageAlt },
                 { "MainHeading", "We Miss You at Quantum Network Monitor!" },
                  {"MainContent", $"Hello! Your free plan has temporarily paused monitoring on these hosts due to inactivity: {emailObj.ExtraMessage}. This helps us manage resources for active users.To keep your services running smoothly, please log in as soon as possible and reactivate monitoring. Consistent monitoring is important for security and customer satisfaction! <br></br><br></br>Instructions for re-enabling hosts:<br></br>Click Reactivate My Hosts below. This will take you to the Quantum Network Monitor Dashboard.<br></br>On the Quantum Network Monitor Dashboard Click the Login button, make sure to use this email address when logging in. You can login with Google, LinkedIn or create an email account<br></br>After you login you will see a list of your hosts {emailObj.ExtraMessage}. Tick enabled for all the hosts you want to enable<br></br>Click the save icon. Your hosts are now re-enabled. Your full alerting service is again active and you can rest assured your customers will always be served."},
                   { "ButtonUrl", $"{AppConstants.FrontendUrl}/dashboard" },
                 { "ButtonText", "Reactivate My Hosts" },
                  { "CurrentYear", emailObj.CurrentYear },
                  { "UnsubscribeUrl", urls.UnsubscribeUrl }
                     };


                var populatedTemplate = PopulateTemplate(template, contentMap);
                // Dont send to fast.
                await Task.Delay(5000);
                results.Add(await SendTemplate(emailObj.UserInfo!.UserID!, emailObj.UserInfo!.Email!, contentMap["EmailTitle"], populatedTemplate, urls));

            }
        }
        return results;

    }

    public async Task<List<ResultObj>> UserProcessorExpire(List<GenericEmailObj> emailObjs)
    {
        var results = new List<ResultObj>();
        var result = new ResultObj();
        string? template = null;
        if (_disableEmailAlert)
        {
            result.Success = false;
            result.Message += " Error : Emails are disabled in appsettings.json (DisableEmailAlert=true) . ";
            results.Add(result);
            return results;
        }
        try
        {
            template = File.ReadAllText("./templates/user-message-template.html");
        }
        catch (Exception e)
        {

            result.Success = false;
            result.Message = $" Error : Could not open file /templates/user-message-template.html : Error was : {e.Message} .";
            results.Add(result);
            return results;
        }
        if (template == null)
        {
            result.Success = false;
            result.Message = " Error : file ./templates/user-message-template.html returns null .";
            results.Add(result);
            return results;
        }

        foreach (var emailObj in emailObjs)
        {
            var urls = GetUrls(emailObj.UserInfo);
            if (!urls.Success)
            {
                result = new ResultObj();
                result.Success = false;
                result.Message = urls.Message;
                results.Add(result);
            }

            else
            {
                var contentMap = new Dictionary<string, string>
                    {
                        { "EmailTitle", "Action Required: Your Quantum Network Monitor Agent"},
                        { "HeaderImageUrl",  BuildUrl(emailObj as IGenericEmailObj)},
                        { "HeaderImageAlt", emailObj.HeaderImageAlt },
                        { "MainHeading", "Quantum Network Monitor Agent inactive!" },
                        { "MainContent", $"Hello! Your Quantum Network Monitor Agent has been temporarily paused on these hosts due to inactivity: {emailObj.ExtraMessage}. This action helps us allocate resources effectively to active agents. To ensure uninterrupted services and maintain security, please reactivate your agent by re-authenticating at your earliest convenience.<br></br><br></br>Instructions for reactivating your agent:<br></br>1. Open the Quantum Network Monitor Agent app on the device where it was originally installed, if you no longer have the agent instaled and want to continue using the service then download and install the app on the same, or a new, device using the same email address.<br></br>2. Follow the prompts to authorize your agent, similar to the initial setup process.<br></br>Once reactivated, monitoring will resume for the previously assigned hosts, and your full alerting service will be restored, ensuring your customers continue to receive optimal service.<br></br>To avoid having your agent deactivated simply run the agent for at least six hours once every three months."},
                        { "ButtonUrl", $"{AppConstants.FrontendUrl}/dashboard" },
                        { "ButtonText", "Login to Manage My Hosts" },
                        { "CurrentYear", emailObj.CurrentYear },
                        { "UnsubscribeUrl", urls.UnsubscribeUrl }
                     };


                var populatedTemplate = PopulateTemplate(template, contentMap);
                // Dont send to fast.
                await Task.Delay(5000);
                results.Add(await SendTemplate(emailObj.UserInfo!.UserID!, emailObj.UserInfo!.Email!, contentMap["EmailTitle"], populatedTemplate, urls));

            }
        }
        return results;

    }


    public async Task<List<ResultObj>> UpgradeAccounts(List<GenericEmailObj> emailObjs)
    {
        var results = new List<ResultObj>();
        var result = new ResultObj();
        string? template = null;
        try
        {
            template = File.ReadAllText("./templates/user-message-template.html");
        }
        catch (Exception e)
        {

            result.Success = false;
            result.Message = $" Error : Could not open file /templates/user-message-template.html : Error was : {e.Message} .";
            results.Add(result);
            return results;
        }
        if (template == null)
        {
            result.Success = false;
            result.Message = " Error : file ./templates/user-message-template.html returns null .";
            results.Add(result);
            return results;
        }

        foreach (var emailObj in emailObjs)
        {
            var urls = GetUrls(emailObj.UserInfo);
            if (!urls.Success)
            {
                result = new ResultObj();
                result.Success = false;
                result.Message = urls.Message;
                results.Add(result);
            }

            else
            {
                var contentMap = new Dictionary<string, string>
            {
                 { "EmailTitle", "Complimentary 6-Month Standard Plan Upgrade from Quantum Network Monitor"},
                { "HeaderImageUrl",  BuildUrl(emailObj as IGenericEmailObj)},
                { "HeaderImageAlt", emailObj.HeaderImageAlt },
                 { "MainHeading", "Our Apology and a Special Offer from Quantum Network Monitor" },
                  { "MainContent", "<p>We've noticed an issue where our reminder email for inactive accounts failed to send. Consequently, the monitoring of your hosts was inadvertently paused, and we deeply apologize for any inconvenience this may have caused.</p><p>To rectify this, we're offering you a complimentary upgrade to our Standard Plan for 6 months. This upgrade includes:</p><ul><li>Monitoring for up to 50 hosts</li><li>Enhanced capabilities: ICMP, Http, Dns, Raw Connect, Smtp Ping, and Quantum Ready checks</li><li>Email support</li><li>6-month full response data retention</li></ul><p>To take advantage of this upgrade and resume monitoring, please log in to your account and re-enable the hosts you wish to monitor. You can also add new hosts to fully utilize the features of the Standard Plan.</p><p>We sincerely hope this gesture underscores our commitment to your satisfaction and trust in our services. If you have any questions or require assistance, please feel free to contact us.</p><p>Thank you for your understanding, and we look forward to serving your network monitoring needs.</p><p>Warm regards,</p><p>Mahadeva<br>Tech Support<br>Quantum Network Monitor Team</p>" },
                  { "ButtonUrl", $"{AppConstants.FrontendUrl}/dashboard" },
                 { "ButtonText", "Use your email Address to Login" },
                  { "CurrentYear", emailObj.CurrentYear },
                  { "UnsubscribeUrl", urls.UnsubscribeUrl }
            };


                var populatedTemplate = PopulateTemplate(template, contentMap);
                // Dont send to fast.
                await Task.Delay(5000);
                results.Add(await SendTemplate(emailObj.UserInfo!.UserID!, emailObj.UserInfo!.Email!, contentMap["EmailTitle"], populatedTemplate, urls));

            }
        }
        return results;

    }
    private string BuildUrl(IGenericEmailObj genericEmailObj)
    {
        StringBuilder sb = new StringBuilder(genericEmailObj.HeaderImageUri);
        sb.TrimEnd(new char[] { ':', '/' });
        sb.Append("/Email/Logo");
        //sb.Append(genericEmailObj.HeaderImageFile);
        sb.Append("?id=");
        if (genericEmailObj != null && !string.IsNullOrEmpty(genericEmailObj.ID.ToString()))
        {
            sb.Append(EncryptHelper.EncryptStrUrlCoded(_emailEncryptKey, genericEmailObj.ID.ToString()));
        }
        return sb.ToString();
    }

    public bool VerifyEmail(UserInfo userInfo, IAlertable monitorStatusAlert)
    {
        bool isValid = false;
        // Validate email format

        if (!String.IsNullOrEmpty(monitorStatusAlert.AddUserEmail))
        {

            try
            {
                var mailAddress = new System.Net.Mail.MailAddress(monitorStatusAlert.AddUserEmail);
                isValid = monitorStatusAlert.IsEmailVerified;
                userInfo.Email = monitorStatusAlert.AddUserEmail;
            }
            catch (FormatException)
            {
                _logger.LogWarning(" Warning : Invalid email format: " + monitorStatusAlert.AddUserEmail);
            }

        }
        else
        {
            isValid = userInfo.Email_verified;
        }

        return isValid;
    }
    public class EmailUrls
    {
        public string ResubscribeUrl { get; set; } = "";
        public string UnsubscribeUrl { get; set; } = "";
        public string EncryptEmailAddressStr { get; set; } = "";
        public string EncryptUserID { get; set; } = "";
        public string VerifyUrl { get; set; } = "";
        public bool Success { get; set; } = false;
        public string Message { get; set; } = "";

        // Default constructor maintains the property initializers above
        public EmailUrls() { }

        // Constructor that allows setting all properties
        public EmailUrls(string resubscribeUrl, string unsubscribeUrl,
                        string encryptEmailAddressStr, string encryptUserID, string verifyUrl,
                        bool success, string message)
        {
            ResubscribeUrl = resubscribeUrl;
            UnsubscribeUrl = unsubscribeUrl;
            EncryptEmailAddressStr = encryptEmailAddressStr;
            EncryptUserID = encryptUserID;
            VerifyUrl = verifyUrl;
            Success = success;
            Message = message;
        }
    }

}

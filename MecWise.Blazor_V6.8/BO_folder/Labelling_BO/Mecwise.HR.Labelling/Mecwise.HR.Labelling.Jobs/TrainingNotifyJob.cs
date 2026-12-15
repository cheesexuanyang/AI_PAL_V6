#region "Imports"
using ePlatform.CommonClasses;
using MecWise.Messenger.Server.Entities;
using MecWise.Messenger.Server.Services;
using MecWise.ServiceBase;
using System;
using System.Configuration;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
#endregion

namespace Mecwise.HR.Labelling.Jobs
{
    /// <summary>
    /// The MecWise Job Service job that sends the training notifications (TrainingNotifier). Set up in the Job Service's two
    /// configs under one key, with the schedule "ByMinute;0,0" (deploy\notify_job\README.md); it reads the cloud on
    /// minutes 0, 5, 10, ... only.
    /// </summary>
    public class TrainingNotifyJob : IMecWiseJobService
    {
        // The Job Service has no "every 5 minutes" schedule. ByMinute starts the job every minute (each time a new process),
        // and the job looks at the cloud on every 5th minute only: one schedule line instead of twelve Hourly ones
        // (30 Nov 2026).
        public const int CheckEveryMinutes = 5;

        public void Dispose()
        {
            GC.SuppressFinalize(this);
        }

        public bool Execute(EPSession session, string jobID)
        {
            if (DateTime.Now.Minute % CheckEveryMinutes != 0) return true;
            JobLog log = new JobLog();
            try
            {
                string connect, container, why;
                if (!TrainingCloudSettings.Read(SettingsFile(), out connect, out container, out why))
                {
                    log.Write("No training notifications: " + why + ".");
                    return false;
                }
                BlobCloud cloud = BlobCloud.Open(connect, container, out why);
                if (cloud == null)
                {
                    log.Write("No training notifications: " + why + ".");
                    return false;
                }
                string site = SiteName(session);
                if (site.Length == 0)
                {
                    log.Write("No training notifications: the database didn't say which MecWise this is.");
                    return false;
                }
                new TrainingNotifier(cloud, new MecWiseNotiSender(session, log.Write), new SqlEmployeeLookup(session), site, log.Write).Run(DateTime.UtcNow);
                return true;
            }
            catch (Exception ex)
            {
                log.Write("The check stopped: " + (ex.GetBaseException().Message ?? ex.GetType().Name));
                return false;
            }
        }

        /// <summary>
        /// The API's appSettings.config, from the job launcher's setting LABELLING.APPSETTINGS.FILE: a full path, or one that
        /// starts with ~\ (the Jobs folder, as the Job Service's own settings write it). "" when the setting is missing.
        /// </summary>
        public static string SettingsFile()
        {
            string file = (ConfigurationManager.AppSettings[TrainingCloudSettings.FileSetting] ?? "").Trim();
            if (file.StartsWith("~\\", StringComparison.Ordinal) || file.StartsWith("~/", StringComparison.Ordinal))
            {
                file = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, file.Substring(2)));
            }
            return file;
        }

        /// <summary>This MecWise as the training orders name it ("site"): its SQL Server and database.</summary>
        public static string SiteName(EPSession session)
        {
            object v = session.GetAVal("SELECT CAST(@@SERVERNAME AS NVARCHAR(128)) + N'/' + DB_NAME()");
            return v == null || v is DBNull ? "" : v.ToString().Trim();
        }
    }

    /// <summary>
    /// A MecWise user's employee id, as the login finds it (LoginRepository.GetUserProfiles: SV_SC_USER_PROFILE.EMPE_ID).
    /// The Inbox reads an employee's notifications by company and employee id (Session.EmpeID), so that is who gets them.
    /// </summary>
    public sealed class SqlEmployeeLookup : IEmployeeLookup
    {
        readonly EPSession _session;

        public SqlEmployeeLookup(EPSession session)
        {
            _session = session;
        }

        // The link table can be read and links some user to an employee; a lookup that silently found nothing for
        // everyone would otherwise look like "this user has no employee id".
        public string Check()
        {
            object n = _session.GetAVal(_session.SqlExpr("SELECT COUNT(*) FROM %<:DbOwner>SV_SC_USER_PROFILE WHERE ISNULL(EMPE_ID, N'') <> N''"));
            int count;
            return n != null && !(n is DBNull) && int.TryParse(n.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out count) && count > 0
                ? "" : "SV_SC_USER_PROFILE gave no user with an employee id";
        }

        public string EmployeeOf(string userId)
        {
            object v = _session.GetAVal(_session.SqlExpr("SELECT TOP 1 EMPE_ID FROM %<:DbOwner>SV_SC_USER_PROFILE WHERE USER_ID = %s", userId));
            return v == null || v is DBNull ? "" : v.ToString().Trim();
        }
    }

    /// <summary>
    /// Sends through the Messenger, as its own job does (MecWiseNotiJobService): MecWiseNotiService.SendNotificationAsync
    /// saves the Inbox row and pushes it to the PC and the phone app.
    /// </summary>
    public sealed class MecWiseNotiSender : INotificationSender
    {
        // Shown as the pop-up's first line on a phone (the Messenger sends Sender, then Title).
        public const string SenderName = "AI training";
        // "MecWise Notification": with 1905000055, the group the Inbox's Notification tab shows (INBOX.cs _NOTI_GRP_ID1;
        // the same id on every site, as INBOX.cs counts on). The MecWise notifications already in it carry
        // "<company>:NOTIFICATION" as their AppRefID, so these do too.
        public const string NotificationGroup = "1905000054";

        readonly EPSession _session;
        readonly Action<string> _log;

        public MecWiseNotiSender(EPSession session, Action<string> log = null)
        {
            _session = session;
            _log = log ?? (s => { });
        }

        public string Send(TrainingNotice notice)
        {
            MecWiseNotiService service = new MecWiseNotiService(_session);
            System.Threading.Tasks.Task<string> sending;
            try
            {
                sending = service.SendNotificationAsync(Message(notice));
            }
            catch (Exception ex) when (ex is FileNotFoundException || ex is FileLoadException || ex is TypeLoadException || ex is MissingMemberException)
            {
                // The push part of the Messenger couldn't even load in this process, so SendNotificationAsync never ran and
                // saved nothing (its body catches everything else). Found 30 Nov 2026: the Job Service binds the Messenger
                // DLLs in its Jobs folder, which want Microsoft.Azure.NotificationHubs 4.2.0.0, and that folder has none
                // (Jobs\Messenger has 2.16). The notification then goes to the Inbox only, without the pop-up.
                _log("The Messenger's pop-up part can't load here (" + ex.Message + "): \"" + notice.Title + "\" is saved to the Inbox only.");
                service.SaveNotification(Message(notice));
                return "";
            }
            return sending.Result ?? "";
        }

        private static MecWiseNotiBase Message(TrainingNotice notice)
        {
            MecWiseNotiBase noti = new MecWiseNotiBase
            {
                Sender = SenderName,
                Title = notice.Title,
                Message = "<p>" + WebUtility.HtmlEncode(notice.Body) + "</p>",       // the Inbox shows the message as HTML
                AppRefID = notice.Company + ":NOTIFICATION",
                MsgGrpID = NotificationGroup,
                NotiStatus = NotiStatus.Completed                                    // sent now, not left for the Messenger's own job
            };
            noti.RecipientTags.Add(notice.RecipientTag);
            return noti;
        }
    }

    /// <summary>
    /// The job's log: MecWise.JobServiceV5\Logs\MecWiseTrainingNotify_yyyyMM.log, next to the Job Service's own logs. Many
    /// checks can write at once (missed ticks start together after the PC wakes up), so the file is shared, each line
    /// carries its process id, and a line that can't be written is dropped rather than stopping the job.
    /// </summary>
    public sealed class JobLog
    {
        readonly string _folder;

        public JobLog()
        {
            _folder = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "Logs"));
        }

        public void Write(string message)
        {
            DateTime now = DateTime.Now;
            byte[] line = Encoding.UTF8.GetBytes(now.ToString("yyMMdd HH:mm:ss", CultureInfo.InvariantCulture) + "  [" +
                                                 Process.GetCurrentProcess().Id.ToString(CultureInfo.InvariantCulture) + "] " + message + Environment.NewLine);
            string file = Path.Combine(_folder, "MecWiseTrainingNotify_" + now.ToString("yyyyMM", CultureInfo.InvariantCulture) + ".log");
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    Directory.CreateDirectory(_folder);
                    using (FileStream fs = new FileStream(file, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
                    {
                        fs.Write(line, 0, line.Length);
                    }
                    return;
                }
                catch (IOException)
                {
                    Thread.Sleep(100);
                }
                catch (Exception)
                {
                    return;
                }
            }
        }
    }
}

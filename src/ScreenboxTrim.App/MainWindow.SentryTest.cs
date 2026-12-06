using Microsoft.UI.Xaml.Automation.Peers;

namespace ScreenboxTrim;

// Test only (SCREENBOXTRIM_TEST_SENTRY=1, on a build made with -p:TrimboxSentryDsn=...): Home's question is answered
// with "Send reports" like a person would, then one labelled test report goes to Sentry (environment "test").
// Logs test.sentry.* lines; Sentry's own messages (test.sentry_log) show whether its server accepted the report.
public sealed partial class MainWindow
{
    private async void RunSentryTest()
    {
        try
        {
            await Task.Delay(2000);
            App.Event("test.sentry.before", $"available={Telemetry.Available}; on={Telemetry.IsOn}; notice={ReportsNotice.IsOpen}; card={PrivacyCard.Visibility}");
            new ButtonAutomationPeer(ReportsYesButton).Invoke();
            await Task.Delay(500);
            App.Event("test.sentry.after_yes", $"on={Telemetry.IsOn}; notice={ReportsNotice.IsOpen}; toggle={ReportsToggle.IsOn}; saved={_settings.ShareReports}");
            string id = await Task.Run(Telemetry.SendTestReport);
            App.Event("test.sentry.sent", "eventId=" + id);
            await Task.Delay(3000);
            App.Event("test.sentry.done", "finished");
        }
        catch (Exception ex) { App.Log("sentry test", ex); }
    }
}

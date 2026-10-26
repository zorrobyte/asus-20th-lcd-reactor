using System.Security;

namespace Rog20Monitor;

/// <summary>
/// The engine's scheduled task (at logon, highest privileges, no time limit, not stopped on battery, never a second
/// instance, <c>--background</c>). One definition for everything that registers it: Rog20Control's "Start with
/// Windows" and task repair (as the signed-in user, through UAC) and the installer (as SYSTEM, for the installing
/// user, through <c>Rog20Monitor --install-task</c>).
/// </summary>
public static class EngineTask
{
    /// <summary>The task's name in Task Scheduler's root folder.</summary>
    public const string Name = "Rog20Monitor";

    /// <summary>
    /// Task Scheduler XML. <paramref name="userName"/> (DOMAIN\user) is the account whose logon triggers it and
    /// <paramref name="userSid"/> the account it runs as. <paramref name="grantUser"/> adds a security descriptor that
    /// lets that user (not elevated) query and run the task, which the installer needs because it registers the task
    /// as SYSTEM; a task the user registers themselves is theirs already.
    /// </summary>
    public static string Xml(string enginePath, string userName, string userSid, string registeredBy = "Rog20Control", bool grantUser = false)
    {
        string Esc(string s) => SecurityElement.Escape(s);
        string sd = grantUser
            ? $"\n    <SecurityDescriptor>D:(A;;FA;;;SY)(A;;FA;;;BA)(A;;GRGX;;;{Esc(userSid)})</SecurityDescriptor>"
            : "";
        return $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo>
                <Description>ROG Edition 20: Rog20Monitor engine for the screens, fans and RGB (registered by {Esc(registeredBy)}).</Description>{sd}
              </RegistrationInfo>
              <Triggers>
                <LogonTrigger>
                  <Enabled>true</Enabled>
                  <UserId>{Esc(userName)}</UserId>
                  <Delay>PT5S</Delay>
                </LogonTrigger>
              </Triggers>
              <Principals>
                <Principal id="Author">
                  <UserId>{Esc(userSid)}</UserId>
                  <LogonType>InteractiveToken</LogonType>
                  <RunLevel>HighestAvailable</RunLevel>
                </Principal>
              </Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <AllowHardTerminate>true</AllowHardTerminate>
                <StartWhenAvailable>false</StartWhenAvailable>
                <IdleSettings>
                  <StopOnIdleEnd>false</StopOnIdleEnd>
                  <RestartOnIdle>false</RestartOnIdle>
                </IdleSettings>
                <AllowStartOnDemand>true</AllowStartOnDemand>
                <Enabled>true</Enabled>
                <Hidden>false</Hidden>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <Priority>5</Priority>
              </Settings>
              <Actions Context="Author">
                <Exec>
                  <Command>{Esc(enginePath)}</Command>
                  <Arguments>--background</Arguments>
                  <WorkingDirectory>{Esc(Path.GetDirectoryName(enginePath)!)}</WorkingDirectory>
                </Exec>
              </Actions>
            </Task>
            """;
    }
}

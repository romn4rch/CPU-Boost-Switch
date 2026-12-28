using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;

namespace CPUBoostSwitch;

internal static class InstanceObjects
{
    private static SecurityIdentifier CurrentUser()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return identity.User ?? throw new UnauthorizedAccessException();
    }

    private static void Check(ObjectSecurity security, SecurityIdentifier user)
    {
        var descriptor = new RawSecurityDescriptor(security.GetSecurityDescriptorBinaryForm(), 0);
        if (descriptor.Owner != user || descriptor.DiscretionaryAcl is not { Count: 1 } acl ||
            acl[0] is not CommonAce rule || rule.SecurityIdentifier != user ||
            rule.AceQualifier != AceQualifier.AccessAllowed) throw new UnauthorizedAccessException();
    }

    internal static Mutex Acquire(string name, out bool first)
    {
        var user = CurrentUser();
        var security = new MutexSecurity();
        security.SetOwner(user);
        security.AddAccessRule(new MutexAccessRule(user, MutexRights.FullControl, AccessControlType.Allow));
        var mutex = MutexAcl.Create(true, name, out first, security);
        if (first) return mutex;
        try { Check(mutex.GetAccessControl(), user); return mutex; }
        catch { mutex.Dispose(); throw; }
    }

    internal static EventWaitHandle ShowEvent(string name, bool first)
    {
        var user = CurrentUser();
        if (!first)
        {
            var existing = EventWaitHandleAcl.OpenExisting(name, EventWaitHandleRights.Modify | EventWaitHandleRights.ReadPermissions);
            try { Check(existing.GetAccessControl(), user); return existing; }
            catch { existing.Dispose(); throw; }
        }
        var security = new EventWaitHandleSecurity();
        security.SetOwner(user);
        security.AddAccessRule(new EventWaitHandleAccessRule(user, EventWaitHandleRights.FullControl, AccessControlType.Allow));
        var handle = EventWaitHandleAcl.Create(false, EventResetMode.AutoReset, name, out var created, security);
        if (created) return handle;
        handle.Dispose();
        throw new IOException("Show event already exists.");
    }

    internal static NamedPipeServerStream Pipe(string name) => new(name, PipeDirection.InOut, 1,
        PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly | PipeOptions.FirstPipeInstance);

    internal static async Task ReplyAsync(NamedPipeServerStream server, int code, CancellationToken token)
    {
        var reply = System.Text.Encoding.ASCII.GetBytes(code.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\n");
        await server.WriteAsync(reply, token);
        // Disconnect discards unread bytes. Give the single-request client time
        // to consume the reply and close, without an unbounded WaitForPipeDrain.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(1));
        try { _ = await server.ReadAsync(new byte[1], deadline.Token); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
        catch (IOException) { }
    }
}

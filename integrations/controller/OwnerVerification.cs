using System;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using Windows.Foundation;
using Windows.Security.Credentials.UI;

// Use the desktop interop interface. Never accept a verification result over IPC.
internal static class OwnerVerification {
    [ComImport,Guid("39E050C3-4E74-441A-8DC0-B81104DF949C"),InterfaceType(ComInterfaceType.InterfaceIsIInspectable)]
    interface IVerifier {
        [return:MarshalAs(UnmanagedType.IInspectable)]
        object RequestVerificationForWindowAsync(IntPtr window,[MarshalAs(UnmanagedType.HString)] string message,ref Guid iid);
    }
    static IVerifier Factory(){
        return (IVerifier)WindowsRuntimeMarshal.GetActivationFactory(typeof(UserConsentVerifier));
    }
    internal static async Task<string> Availability(){
        try{
            var result=await UserConsentVerifier.CheckAvailabilityAsync();
            if(result!=UserConsentVerifierAvailability.Available)return result.ToString();
            return Factory()==null?"Unavailable":"Available";
        }catch{return "Unavailable";}
    }
    internal static async Task<string> Verify(IntPtr hwnd,string message,CancellationToken cancel){
        if(hwnd==IntPtr.Zero||await Availability()!="Available")return "unavailable";
        cancel.ThrowIfCancellationRequested();
        var iid=new Guid("fd596ffd-2318-558f-9dbe-d21df43764a5");
        var operation=(IAsyncOperation<UserConsentVerificationResult>)Factory().RequestVerificationForWindowAsync(hwnd,message,ref iid);
        // Cancellation is best-effort for the OS dialog. It must not block our
        // deadline callback or determine how long the caller waits.
        using(cancel.Register(()=>ThreadPool.QueueUserWorkItem(_=>{try{operation.Cancel();}catch{}}))){
            var result=await operation.AsTask();
            return result==UserConsentVerificationResult.Verified?"verified":"declined";
        }
    }
    internal static async Task<string> WaitForDecision(Task<string> decision,CancellationToken deadline){
        var expired=Task.Delay(Timeout.Infinite,deadline);
        if(await Task.WhenAny(decision,expired)!=decision||deadline.IsCancellationRequested){
            ObserveLateResult(decision);
            return "verification_timeout";
        }
        return await decision;
    }
    static async void ObserveLateResult(Task<string> decision){
        try{await decision.ConfigureAwait(false);}catch{}
    }
    internal static async Task<string> Confirm(string command,CancellationToken cancel){
        var p=command.Split(' ');
        string who=p[0]=="default"?"the default for all agents":p[0]+" "+p[1];
        string message="Keebzy: "+(p[2]=="inherit"?"Remove override for ":"Set "+p[2]+" for ")+who+"."+
            (p[2]=="autopilot"?" Future actions can run without review.":" Only future actions change.");
        using(var form=new System.Windows.Forms.Form()){
            form.Text="Keebzy mode confirmation";
            form.StartPosition=System.Windows.Forms.FormStartPosition.CenterScreen;
            form.FormBorderStyle=System.Windows.Forms.FormBorderStyle.FixedDialog;
            form.ControlBox=false;
            form.ClientSize=new System.Drawing.Size(480,116);
            form.Controls.Add(new System.Windows.Forms.Label{Text=message,Left=20,Top=20,Width=440,Height=85,
                Font=System.Drawing.SystemFonts.MessageBoxFont,UseMnemonic=false});
            form.Show();
            try{return await WaitForDecision(Verify(form.Handle,message,cancel),cancel);}
            catch(OperationCanceledException){return cancel.IsCancellationRequested?"verification_timeout":"cancelled";}
            catch{return "verification_unavailable";}
            finally{form.Close();}
        }
    }
}

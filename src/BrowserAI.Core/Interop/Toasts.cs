// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace BrowserAI.Interop;

/// <summary>
/// The Windows Runtime calls the update toasts need, and the COM registration of the toast
/// activator, declared by hand.
/// </summary>
/// <remarks>
/// <para>
/// Each interface declares its methods in the order of Windows' own metadata, up to the last one
/// BrowserAI calls, the ones it never calls included, because a method is found by its position.
/// <c>ToastInteropTests</c> compares ids and order with the files in <c>System32\WinMetadata</c>.
/// </para>
/// <para>
/// An <c>HSTRING</c> is an <see cref="nint"/>, made and freed by <see cref="HString"/>, and a WinRT
/// <c>boolean</c> is a <see cref="byte"/>.
/// </para>
/// </remarks>
internal static partial class ToastInterop
{
    /// <summary><c>CLSCTX_LOCAL_SERVER</c>.</summary>
    public const uint LocalServer = 4;

    /// <summary>
    /// <c>REGCLS_SINGLEUSE</c>: COM starts another process for the next activation, so a second click
    /// never goes to a process that is already busy with the first.
    /// </summary>
    public const uint SingleUse = 0;

    /// <summary><c>CLASS_E_NOAGGREGATION</c>.</summary>
    public const int NoAggregation = unchecked((int)0x80040110);

    /// <summary><c>E_NOINTERFACE</c>.</summary>
    public const int NoInterface = unchecked((int)0x80004002);

    /// <summary>The runtime class a toast's content is parsed into.</summary>
    public const string XmlDocumentClass = "Windows.Data.Xml.Dom.XmlDocument";

    /// <summary>The runtime class of a toast.</summary>
    public const string ToastNotificationClass = "Windows.UI.Notifications.ToastNotification";

    /// <summary>The runtime class whose statics make a notifier and read the history.</summary>
    public const string ToastNotificationManagerClass = "Windows.UI.Notifications.ToastNotificationManager";

    /// <summary>The runtime class of a toast's bound values.</summary>
    public const string NotificationDataClass = "Windows.UI.Notifications.NotificationData";

    /// <summary>The id of <see cref="IToastNotificationFactory"/>.</summary>
    public static readonly Guid ToastNotificationFactoryId = new("04124B20-82C6-4229-B109-FD9ED4662B53");

    /// <summary>The id of <see cref="IToastNotificationManagerStatics"/>.</summary>
    public static readonly Guid ToastNotificationManagerStaticsId = new("50AC103F-D235-4598-BBEF-98FE4D1A3AD4");

    /// <summary>The id of <see cref="IToastNotificationManagerStatics2"/>.</summary>
    public static readonly Guid ToastNotificationManagerStatics2Id = new("7AB93C52-0E48-4750-BA9D-1A4113981847");

    /// <summary>Makes an instance of a runtime class. The caller owns the <c>IInspectable</c>.</summary>
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("combase.dll", EntryPoint = "RoActivateInstance", SetLastError = false)]
    internal static partial int RoActivateInstance(nint activatableClassId, out nint instance);

    /// <summary>One interface of a runtime class's activation factory or statics. The caller owns it.</summary>
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("combase.dll", EntryPoint = "RoGetActivationFactory", SetLastError = false)]
    internal static partial int RoGetActivationFactory(nint activatableClassId, in Guid interfaceId, out nint factory);

    /// <summary>
    /// Makes an <c>HSTRING</c> with a copy of a string, zero for an empty one. The caller owns it.
    /// </summary>
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("combase.dll", EntryPoint = "WindowsCreateString", SetLastError = false, StringMarshalling = StringMarshalling.Utf16)]
    internal static partial int WindowsCreateString(string source, uint length, out nint value);

    /// <summary>
    /// The characters an <c>HSTRING</c> holds, not copied: valid only while the <c>HSTRING</c> lives.
    /// The length is in UTF-16 code units.
    /// </summary>
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("combase.dll", EntryPoint = "WindowsGetStringRawBuffer", SetLastError = false)]
    internal static partial nint WindowsGetStringRawBuffer(nint value, out uint length);

    /// <summary>Frees an <c>HSTRING</c>.</summary>
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("combase.dll", EntryPoint = "WindowsDeleteString", SetLastError = false)]
    internal static partial int WindowsDeleteString(nint value);

    /// <summary>
    /// The application id this process runs under, which Velopack sets in every installed process. It
    /// fails when none is set.
    /// </summary>
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("shell32.dll", EntryPoint = "GetCurrentProcessExplicitAppUserModelID", SetLastError = false, StringMarshalling = StringMarshalling.Utf16)]
    internal static partial int GetCurrentProcessExplicitAppUserModelID(out string? appId);

    /// <summary>
    /// Registers a class object, so that COM hands this process the next activation of its class. The
    /// cookie goes to <see cref="CoRevokeClassObject"/>.
    /// </summary>
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("ole32.dll", EntryPoint = "CoRegisterClassObject", SetLastError = false)]
    internal static partial int CoRegisterClassObject(in Guid classId, nint unknown, uint context, uint flags, out uint cookie);

    /// <summary>Takes back the registration of a class object.</summary>
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("ole32.dll", EntryPoint = "CoRevokeClassObject", SetLastError = false)]
    internal static partial int CoRevokeClassObject(uint cookie);

    /// <summary>
    /// Keeps the multi-threaded apartment alive without a thread in it, so that a class object
    /// registered there stays registered while the caller awaits its click. The cookie goes to
    /// <see cref="CoDecrementMTAUsage"/>.
    /// </summary>
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("ole32.dll", EntryPoint = "CoIncrementMTAUsage", SetLastError = false)]
    internal static partial int CoIncrementMTAUsage(out nint cookie);

    /// <summary>Takes back what <see cref="CoIncrementMTAUsage"/> counted.</summary>
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("ole32.dll", EntryPoint = "CoDecrementMTAUsage", SetLastError = false)]
    internal static partial int CoDecrementMTAUsage(nint cookie);

    /// <summary>The application id this process runs under, or <see langword="null"/> when none is set.</summary>
    public static string? CurrentAppUserModelId() =>
        GetCurrentProcessExplicitAppUserModelID(out var appId) >= 0 && appId is { Length: > 0 } ? appId : null;
}

/// <summary>One <c>HSTRING</c>, freed when disposed.</summary>
internal sealed class HString : IDisposable
{
    /// <summary>The text of an <c>HSTRING</c> the caller owns. The <c>HSTRING</c> is freed.</summary>
    public static string Take(nint value)
    {
        try
        {
            var characters = ToastInterop.WindowsGetStringRawBuffer(value, out var length);

            return length is 0 ? string.Empty : Marshal.PtrToStringUni(characters, (int)length);
        }
        finally
        {
            _ = ToastInterop.WindowsDeleteString(value);
        }
    }

    /// <summary>Makes an <c>HSTRING</c> with a copy of a string.</summary>
    public HString(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        Marshal.ThrowExceptionForHR(ToastInterop.WindowsCreateString(value, (uint)value.Length, out var handle));
        Handle = handle;
    }

    /// <summary>The <c>HSTRING</c>; zero for an empty string.</summary>
    public nint Handle { get; private set; }

    public void Dispose()
    {
        if (Handle != 0)
        {
            _ = ToastInterop.WindowsDeleteString(Handle);
            Handle = 0;
        }
    }
}

/// <summary>
/// The three <c>IInspectable</c> slots every Windows Runtime interface begins with. Never called.
/// </summary>
[GeneratedComInterface]
[Guid("AF86E2E0-B12D-4C6A-9C5A-D7AA65101E90")]
internal partial interface IInspectableSlots
{
    /// <summary>Slot 3.</summary>
    void GetIids(out uint count, out nint interfaceIds);

    /// <summary>Slot 4.</summary>
    nint GetRuntimeClassName();

    /// <summary>Slot 5.</summary>
    int GetTrustLevel();
}

/// <summary><c>IXmlDocument</c>, passed through and never called.</summary>
[GeneratedComInterface]
[Guid("F7F3A506-1E87-42D6-BCFB-B8C809FA5494")]
internal partial interface IXmlDocument : IInspectableSlots
{
}

/// <summary><c>IXmlDocumentIO</c>, to its first method.</summary>
[GeneratedComInterface]
[Guid("6CD0E74E-EE65-4489-9EBF-CA43E87BA637")]
internal partial interface IXmlDocumentIO : IInspectableSlots
{
    /// <summary>Parses XML, an <c>HSTRING</c>, into the document.</summary>
    void LoadXml(nint xml);
}

/// <summary><c>IToastNotificationFactory</c>.</summary>
[GeneratedComInterface]
[Guid("04124B20-82C6-4229-B109-FD9ED4662B53")]
internal partial interface IToastNotificationFactory : IInspectableSlots
{
    /// <summary>A toast with this content.</summary>
    IToastNotification CreateToastNotification(IXmlDocument content);
}

/// <summary><c>IToastNotification</c>, passed through and never called.</summary>
[GeneratedComInterface]
[Guid("997E2675-059E-4E60-8B06-1760917C8B80")]
internal partial interface IToastNotification : IInspectableSlots
{
}

/// <summary><c>IToastNotification2</c>, to <c>put_SuppressPopup</c>.</summary>
[GeneratedComInterface]
[Guid("9DFB9FD1-143A-490E-90BF-B9FBA7132DE7")]
internal partial interface IToastNotification2 : IInspectableSlots
{
    /// <summary>Sets the tag, an <c>HSTRING</c>.</summary>
    void PutTag(nint value);

    /// <summary>Never called.</summary>
    nint GetTag();

    /// <summary>Sets the group, an <c>HSTRING</c>.</summary>
    void PutGroup(nint value);

    /// <summary>Never called.</summary>
    nint GetGroup();

    /// <summary>When not zero, the toast goes to the Notification Centre without a banner.</summary>
    void PutSuppressPopup(byte value);

    /// <summary>Whether it goes to the Notification Centre without a banner. The test suite reads it.</summary>
    byte GetSuppressPopup();
}

/// <summary><c>IToastNotification4</c>, to <c>put_Data</c>.</summary>
[GeneratedComInterface]
[Guid("15154935-28EA-4727-88E9-C58680E2D118")]
internal partial interface IToastNotification4 : IInspectableSlots
{
    /// <summary>Never called.</summary>
    nint GetData();

    /// <summary>The first values of the bound fields.</summary>
    void PutData(INotificationData value);
}

/// <summary><c>IToastNotification6</c>.</summary>
[GeneratedComInterface]
[Guid("43EBFE53-89AE-5C1E-A279-3AECFE9B6F54")]
internal partial interface IToastNotification6 : IInspectableSlots
{
    /// <summary>Never called.</summary>
    byte GetExpiresOnReboot();

    /// <summary>When not zero, Windows removes the toast at the next restart.</summary>
    void PutExpiresOnReboot(byte value);
}

/// <summary><c>IToastNotificationManagerStatics</c>, to its second method.</summary>
[GeneratedComInterface]
[Guid("50AC103F-D235-4598-BBEF-98FE4D1A3AD4")]
internal partial interface IToastNotificationManagerStatics : IInspectableSlots
{
    /// <summary>Never called: a process without a package identity has to name its id.</summary>
    nint CreateToastNotifier();

    /// <summary>The notifier for one application id, an <c>HSTRING</c>.</summary>
    IToastNotifier CreateToastNotifierWithId(nint applicationId);
}

/// <summary><c>IToastNotificationManagerStatics2</c>.</summary>
[GeneratedComInterface]
[Guid("7AB93C52-0E48-4750-BA9D-1A4113981847")]
internal partial interface IToastNotificationManagerStatics2 : IInspectableSlots
{
    /// <summary>The history of this user's toasts.</summary>
    IToastNotificationHistory GetHistory();
}

/// <summary><c>IToastNotificationHistory</c>, to its third method.</summary>
[GeneratedComInterface]
[Guid("5CADDC63-01D3-4C97-986F-0533483FEE14")]
internal partial interface IToastNotificationHistory : IInspectableSlots
{
    /// <summary>Never called.</summary>
    void RemoveGroup(nint group);

    /// <summary>Never called.</summary>
    void RemoveGroupWithId(nint group, nint applicationId);

    /// <summary>
    /// Removes one toast, from the screen too when it is showing. All three arguments are
    /// <c>HSTRING</c>s.
    /// </summary>
    void RemoveGroupedTagWithId(nint tag, nint group, nint applicationId);
}

/// <summary><c>IToastNotifier</c>, to its first method.</summary>
[GeneratedComInterface]
[Guid("75927B93-03F3-41EC-91D3-6E5BAC1B38E7")]
internal partial interface IToastNotifier : IInspectableSlots
{
    /// <summary>Shows a toast.</summary>
    void Show(IToastNotification notification);
}

/// <summary><c>IToastNotifier2</c>, to its first method.</summary>
[GeneratedComInterface]
[Guid("354389C6-7C01-4BD5-9C20-604340CD2B74")]
internal partial interface IToastNotifier2 : IInspectableSlots
{
    /// <summary>
    /// Gives the bound fields of a shown toast new values, and answers a
    /// <c>NotificationUpdateResult</c>. Tag and group are <c>HSTRING</c>s.
    /// </summary>
    int UpdateWithTagAndGroup(INotificationData data, nint tag, nint group);
}

/// <summary><c>INotificationData</c>.</summary>
[GeneratedComInterface]
[Guid("9FFD2312-9D6A-4AAF-B6AC-FF17F0C1F280")]
internal partial interface INotificationData : IInspectableSlots
{
    /// <summary>The values, by name.</summary>
    IStringMap GetValues();

    /// <summary>Never called.</summary>
    uint GetSequenceNumber();

    /// <summary>Orders this set of values among the others: the highest number that is not zero wins.</summary>
    void PutSequenceNumber(uint value);
}

/// <summary><c>IMap&lt;HSTRING, HSTRING&gt;</c>, to <c>Insert</c>.</summary>
/// <remarks>
/// Windows computes the id of such an interface from its signature. <c>ToastInteropTests</c>
/// computes this one again.
/// </remarks>
[GeneratedComInterface]
[Guid("F6D1F700-49C2-52AE-8154-826F9908773C")]
internal partial interface IStringMap : IInspectableSlots
{
    /// <summary>Never called.</summary>
    nint Lookup(nint key);

    /// <summary>Never called.</summary>
    uint GetSize();

    /// <summary>Never called.</summary>
    byte HasKey(nint key);

    /// <summary>Never called.</summary>
    nint GetView();

    /// <summary>
    /// Sets one value, and answers whether it replaced one. Name and value are <c>HSTRING</c>s.
    /// </summary>
    byte Insert(nint key, nint value);
}

/// <summary>
/// <c>INotificationActivationCallback</c>: what COM calls when a toast or one of its buttons is
/// clicked.
/// </summary>
[GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16)]
[Guid("53E31837-6600-4A81-9395-75CFFE746F94")]
internal partial interface INotificationActivationCallback
{
    /// <summary>A click.</summary>
    /// <param name="appUserModelId">The application id the toast was raised under.</param>
    /// <param name="invokedArgs">The arguments the toast or the button carried.</param>
    /// <param name="data">The inputs' values; BrowserAI's toasts have none.</param>
    /// <param name="count">How many.</param>
    void Activate(string appUserModelId, string invokedArgs, nint data, uint count);
}

/// <summary><c>IClassFactory</c>.</summary>
[GeneratedComInterface]
[Guid("00000001-0000-0000-C000-000000000046")]
internal partial interface IClassFactory
{
    /// <summary>
    /// One instance of the class. <c>outer</c> has to be zero, because the class does not aggregate.
    /// </summary>
    void CreateInstance(nint outer, in Guid interfaceId, out nint instance);

    /// <summary>Ignored: this server lives exactly as long as its one activation.</summary>
    void LockServer(int lockServer);
}

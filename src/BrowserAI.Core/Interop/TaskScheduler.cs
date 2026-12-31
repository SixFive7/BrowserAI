// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace BrowserAI.Interop;

/// <summary>The Task Scheduler's COM entry point and the interfaces BrowserAI calls through it.</summary>
/// <remarks>
/// <para>
/// COM and not <c>schtasks.exe</c>: it needs no temporary XML file and no child process, and a
/// failure is an <c>HRESULT</c> instead of a line in the computer's language.
/// </para>
/// <para>
/// A method is found by its position, and nothing checks that at run time: a wrong slot runs the
/// wrong function. So each interface declares every method up to the last one BrowserAI calls, in
/// the order of <c>taskschd.h</c>, the ones it never calls included. <c>InteropLayoutTests</c>
/// compares the order with Microsoft's metadata.
/// </para>
/// <para>
/// <see cref="Variant"/> is written by hand, because the framework's <c>ComVariant</c> crosses a
/// generated interface only with runtime marshalling switched off for the whole assembly.
/// </para>
/// </remarks>
internal static partial class TaskSchedulerInterop
{
    /// <summary><c>TASK_UPDATE</c>: replace a task that is there, and make none.</summary>
    public const int Update = 4;

    /// <summary><c>TASK_CREATE</c>: refused with <see cref="AlreadyExists"/> for a task that is there.</summary>
    public const int Create = 2;

    /// <summary><c>TASK_CREATE_OR_UPDATE</c>.</summary>
    public const int CreateOrUpdate = 6;

    /// <summary>
    /// <c>TASK_LOGON_INTERACTIVE_TOKEN</c>: run as the user, and only while the user is signed in.
    /// </summary>
    public const int InteractiveToken = 3;

    /// <summary><c>VT_BSTR</c>.</summary>
    public const ushort VariantString = 8;

    /// <summary>What the scheduler answers for a task or folder that is not there.</summary>
    public const int NotFound = unchecked((int)0x80070002);

    /// <summary>What the scheduler answers when a task that is to be made is there already.</summary>
    public const int AlreadyExists = unchecked((int)0x800700B7);

    /// <summary>What the scheduler answers for a task that this user may not read.</summary>
    public const int AccessDenied = unchecked((int)0x80070005);

    /// <summary><c>OWNER_SECURITY_INFORMATION</c>: of a security descriptor, the owner alone.</summary>
    public const int OwnerInformation = 1;

    /// <summary><c>TASK_STATE_DISABLED</c>.</summary>
    public const int StateDisabled = 1;

    /// <summary><c>COINIT_MULTITHREADED</c>.</summary>
    public const uint MultiThreaded = 0;

    /// <summary><c>CLSCTX_INPROC_SERVER</c>.</summary>
    private const uint InProcessServer = 1;

    /// <summary><c>CLSID_TaskScheduler</c>.</summary>
    private static readonly Guid TaskSchedulerClass = new("0f87369f-a4e5-4cfc-bd3e-73e6154572dd");

    /// <summary><c>IID_ITaskService</c>.</summary>
    private static readonly Guid TaskServiceInterface = new("2faba4c7-4da9-4013-9697-20cc3fd40f85");

    /// <summary>
    /// Creates the Task Scheduler's service object on this thread, and answers the <c>HRESULT</c>.
    /// </summary>
    public static int CreateService(out ITaskService service) =>
        CoCreateInstance(TaskSchedulerClass, 0, InProcessServer, TaskServiceInterface, out service);

    /// <summary><c>VARIANT</c>, in the two shapes BrowserAI passes: empty, and one <c>BSTR</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct Variant
    {
        /// <summary>The <c>VARTYPE</c>; zero is <c>VT_EMPTY</c>.</summary>
        public ushort Type;

        /// <summary>Reserved.</summary>
        public ushort Reserved1;

        /// <summary>Reserved.</summary>
        public ushort Reserved2;

        /// <summary>Reserved.</summary>
        public ushort Reserved3;

        /// <summary>The <c>BSTR</c> for <see cref="VariantString"/>.</summary>
        public nint Value;

        /// <summary>The value's second half, unused by both shapes.</summary>
        public nint Record;
    }

    /// <summary>Joins this thread to the multi-threaded apartment.</summary>
    /// <param name="reserved">Zero.</param>
    /// <param name="concurrency">One of the <c>COINIT</c> values.</param>
    /// <returns>
    /// <c>S_OK</c> or <c>S_FALSE</c> when joined, <c>RPC_E_CHANGED_MODE</c> when the thread is already in
    /// another apartment.
    /// </returns>
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("ole32.dll", EntryPoint = "CoInitializeEx", SetLastError = false)]
    internal static partial int CoInitializeEx(nint reserved, uint concurrency);

    /// <summary>Leaves the apartment that a successful <see cref="CoInitializeEx"/> joined.</summary>
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("ole32.dll", EntryPoint = "CoUninitialize", SetLastError = false)]
    internal static partial void CoUninitialize();

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("ole32.dll", EntryPoint = "CoCreateInstance", SetLastError = false)]
    private static partial int CoCreateInstance(in Guid classId, nint outer, uint context, in Guid interfaceId, out ITaskService service);
}

/// <summary>
/// The four <c>IDispatch</c> slots every Task Scheduler interface begins with. Never called: they
/// keep the slots after them in the right place.
/// </summary>
[GeneratedComInterface]
[Guid("00020400-0000-0000-c000-000000000046")]
internal partial interface IDispatchSlots
{
    /// <summary>Slot 3.</summary>
    void GetTypeInfoCount(out uint count);

    /// <summary>Slot 4.</summary>
    void GetTypeInfo(uint index, uint locale, out nint typeInfo);

    /// <summary>Slot 5.</summary>
    void GetIDsOfNames(in Guid interfaceId, nint names, uint count, uint locale, nint dispatchIds);

    /// <summary>Slot 6.</summary>
    void Invoke(int dispatchId, in Guid interfaceId, uint locale, ushort flags, nint parameters, nint result, nint exception, nint argumentError);
}

/// <summary><c>ITaskService</c>, to its fourth method.</summary>
[GeneratedComInterface]
[Guid("2faba4c7-4da9-4013-9697-20cc3fd40f85")]
internal partial interface ITaskService : IDispatchSlots
{
    /// <summary>A folder of registered tasks; <c>\</c> is the root.</summary>
    ITaskFolder GetFolder([MarshalAs(UnmanagedType.BStr)] string path);

    /// <summary>Never called.</summary>
    nint GetRunningTasks(int flags);

    /// <summary>Never called.</summary>
    nint NewTask(uint flags);

    /// <summary>
    /// Connects to this computer's scheduler as the calling user, when every argument is empty.
    /// </summary>
    void Connect(TaskSchedulerInterop.Variant serverName, TaskSchedulerInterop.Variant user, TaskSchedulerInterop.Variant domain, TaskSchedulerInterop.Variant password);
}

/// <summary><c>ITaskFolder</c>, to its tenth method.</summary>
[GeneratedComInterface]
[Guid("8cfac062-a080-4c15-9a88-aa7c2af80dfc")]
internal partial interface ITaskFolder : IDispatchSlots
{
    /// <summary>Never called.</summary>
    [return: MarshalAs(UnmanagedType.BStr)]
    string GetName();

    /// <summary>Never called.</summary>
    [return: MarshalAs(UnmanagedType.BStr)]
    string GetPath();

    /// <summary>Never called.</summary>
    nint GetFolder([MarshalAs(UnmanagedType.BStr)] string path);

    /// <summary>Never called.</summary>
    nint GetFolders(int flags);

    /// <summary>Never called.</summary>
    nint CreateFolder([MarshalAs(UnmanagedType.BStr)] string name, TaskSchedulerInterop.Variant descriptor);

    /// <summary>Never called.</summary>
    void DeleteFolder([MarshalAs(UnmanagedType.BStr)] string name, int flags);

    /// <summary>
    /// One registered task in this folder. It fails with <see cref="TaskSchedulerInterop.NotFound"/>
    /// when there is none.
    /// </summary>
    IRegisteredTask GetTask([MarshalAs(UnmanagedType.BStr)] string path);

    /// <summary>Never called.</summary>
    nint GetTasks(int flags);

    /// <summary>
    /// Deletes a task. It fails with <see cref="TaskSchedulerInterop.NotFound"/> when there is none.
    /// </summary>
    void DeleteTask([MarshalAs(UnmanagedType.BStr)] string name, int flags);

    /// <summary>Registers a task from its XML definition, or replaces it.</summary>
    /// <param name="path">The task's name.</param>
    /// <param name="definition">The Task Scheduler 1.2 XML.</param>
    /// <param name="flags"><see cref="TaskSchedulerInterop.CreateOrUpdate"/>.</param>
    /// <param name="user">Empty: the definition says who.</param>
    /// <param name="password">Empty.</param>
    /// <param name="logonType"><see cref="TaskSchedulerInterop.InteractiveToken"/>.</param>
    /// <param name="descriptor">Empty.</param>
    IRegisteredTask RegisterTask(
        [MarshalAs(UnmanagedType.BStr)] string path,
        [MarshalAs(UnmanagedType.BStr)] string definition,
        int flags,
        TaskSchedulerInterop.Variant user,
        TaskSchedulerInterop.Variant password,
        int logonType,
        TaskSchedulerInterop.Variant descriptor);
}

/// <summary><c>IRegisteredTask</c>, to its fifteenth method.</summary>
[GeneratedComInterface]
[Guid("9c86f320-dee3-4dd1-b972-a303f26b061e")]
internal partial interface IRegisteredTask : IDispatchSlots
{
    /// <summary>Never called.</summary>
    [return: MarshalAs(UnmanagedType.BStr)]
    string GetName();

    /// <summary>Never called.</summary>
    [return: MarshalAs(UnmanagedType.BStr)]
    string GetPath();

    /// <summary>The task's <c>TASK_STATE</c>.</summary>
    int GetState();

    /// <summary>Whether the task is enabled, as a <c>VARIANT_BOOL</c>: zero when it is not.</summary>
    short GetEnabled();

    /// <summary>Never called.</summary>
    void PutEnabled(short enabled);

    /// <summary>
    /// Starts the task now. The parameter, empty or one <c>BSTR</c>, fills <c>$(Arg0)</c> in its
    /// action.
    /// </summary>
    IRunningTask Run(TaskSchedulerInterop.Variant parameters);

    /// <summary>Never called.</summary>
    nint RunEx(TaskSchedulerInterop.Variant parameters, int flags, int sessionId, [MarshalAs(UnmanagedType.BStr)] string user);

    /// <summary>Never called.</summary>
    nint GetInstances(int flags);

    /// <summary>When the task last ran, as an OLE automation date.</summary>
    double GetLastRunTime();

    /// <summary>The last run's result: its exit code, or one of the scheduler's own states.</summary>
    int GetLastTaskResult();

    /// <summary>Never called.</summary>
    int GetNumberOfMissedRuns();

    /// <summary>Never called.</summary>
    double GetNextRunTime();

    /// <summary>Never called.</summary>
    nint GetDefinition();

    /// <summary>The task's definition as the scheduler stored it, in XML.</summary>
    [return: MarshalAs(UnmanagedType.BStr)]
    string GetXml();

    /// <summary>The parts of the task's security descriptor that are asked for, in the text form of Windows.</summary>
    [return: MarshalAs(UnmanagedType.BStr)]
    string GetSecurityDescriptor(int securityInformation);
}

/// <summary><c>IRunningTask</c>, which <see cref="IRegisteredTask.Run"/> returns.</summary>
[GeneratedComInterface]
[Guid("653758fb-7b9a-4f1e-a471-beeb8e9b834e")]
internal partial interface IRunningTask : IDispatchSlots
{
    /// <summary>Never called.</summary>
    [return: MarshalAs(UnmanagedType.BStr)]
    string GetName();

    /// <summary>The instance's identifier, a GUID in braces, for the record.</summary>
    [return: MarshalAs(UnmanagedType.BStr)]
    string GetInstanceGuid();
}

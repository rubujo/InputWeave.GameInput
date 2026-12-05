using System.Runtime.InteropServices;
using InputWeave.GameInput.Interop;

namespace InputWeave.GameInput.Tests;

[TestClass]
[DoNotParallelize]
public sealed class GameInputAutomationTests
{
    [TestMethod]
    public void AutomationIidMatchesOfficialHeader()
    {
        Assert.AreEqual(new Guid("AC2B5C4A-2B8D-49A1-9ECB-69FF8B7466B0"), GameInputIids.IGameInputAutomation);
    }

    [TestMethod]
    public void TryCreateAutomationReturnsFalseOnNoInterfaceAndThrowsOnUnexpectedError()
    {
        using FakeGameInputHost noInterfaceHost = new(unchecked((int)0x80004002), automationPointer: IntPtr.Zero);
        using GameInputClient noInterfaceClient = new(new GameInputComHandle(noInterfaceHost.Pointer));

        bool found = noInterfaceClient.TryCreateAutomation(out GameInputAutomation? automation);

        Assert.IsFalse(found);
        Assert.IsNull(automation);
        Assert.ThrowsExactly<GameInputException>(() => noInterfaceClient.CreateAutomation());

        using FakeGameInputHost failureHost = new(unchecked((int)0x80004005), automationPointer: IntPtr.Zero);
        using GameInputClient failureClient = new(new GameInputComHandle(failureHost.Pointer));

        Assert.ThrowsExactly<GameInputException>(() => failureClient.TryCreateAutomation(out _));
    }

    [TestMethod]
    public void CreateAutomationAndInjectionMethodsForwardArgumentsAndDisposeCleanly()
    {
        using FakeAutomationComObject fakeAutomation = new();
        using FakeGameInputHost fakeClientHost = new(0, fakeAutomation.Pointer);
        GameInputClient client = new(new GameInputComHandle(fakeClientHost.Pointer));

        GameInputAutomation automation = client.CreateAutomation();
        AppLocalDeviceId deviceId = automation.AddDevice(GameInputKind.GameInputKindGamepad);
        Assert.AreEqual(GameInputKind.GameInputKindGamepad, fakeAutomation.LastAddedKind);

        GameInputGamepadState gamepadState = new()
        {
            Buttons = GameInputGamepadButtons.GameInputGamepadA,
            LeftTrigger = 0.75f,
            RightThumbstickY = -0.25f
        };
        automation.InjectGamepadReading(in deviceId, in gamepadState);
        Assert.AreEqual(deviceId, fakeAutomation.LastDeviceId);
        Assert.AreEqual(GameInputGamepadButtons.GameInputGamepadA, fakeAutomation.LastGamepadState.Buttons);
        Assert.AreEqual(0.75f, fakeAutomation.LastGamepadState.LeftTrigger);

        GameInputKeyState[] keys =
        [
            new GameInputKeyState { ScanCode = 0x1E, CodePoint = 'A', VirtualKey = 0x41, IsDeadKey = false }
        ];
        automation.InjectKeyboardReading(in deviceId, keys);
        Assert.AreEqual(1u, fakeAutomation.LastKeyCount);
        Assert.AreEqual(0x1Eu, fakeAutomation.LastKeyState.ScanCode);

#if NET8_0_OR_GREATER
        automation.InjectKeyboardReading(in deviceId, ReadOnlySpan<GameInputKeyState>.Empty);
        Assert.AreEqual(0u, fakeAutomation.LastKeyCount);
#endif

        GameInputMouseState mouseState = new()
        {
            Buttons = GameInputMouseButtons.GameInputMouseLeftButton,
            PositionX = 120,
            PositionY = -40
        };
        automation.InjectMouseReading(in deviceId, in mouseState);
        Assert.AreEqual(GameInputMouseButtons.GameInputMouseLeftButton, fakeAutomation.LastMouseState.Buttons);
        Assert.AreEqual(120, fakeAutomation.LastMouseState.PositionX);

        automation.RemoveDevice(in deviceId);
        Assert.AreEqual(deviceId, fakeAutomation.LastRemovedDeviceId);

        automation.Dispose();
        client.Dispose();

        Assert.AreEqual(0, fakeAutomation.RefCount);
        Assert.AreEqual(0, fakeClientHost.RefCount);
        Assert.ThrowsExactly<ObjectDisposedException>(() => automation.AddDevice(GameInputKind.GameInputKindGamepad));
    }

    [TestMethod]
    public void AutomationMethodsThrowGameInputExceptionWhenNativeCallFails()
    {
        using FakeAutomationComObject fakeAutomation = new()
        {
            NextResult = GameInputHResult.DeviceNotFound
        };
        using FakeGameInputHost fakeClientHost = new(0, fakeAutomation.Pointer);
        using GameInputClient client = new(new GameInputComHandle(fakeClientHost.Pointer));
        using GameInputAutomation automation = client.CreateAutomation();

        AppLocalDeviceId deviceId = default;
        GameInputGamepadState gamepadState = default;
        GameInputMouseState mouseState = default;

        Assert.ThrowsExactly<GameInputException>(() => automation.AddDevice(GameInputKind.GameInputKindGamepad));
        Assert.ThrowsExactly<GameInputException>(() => automation.RemoveDevice(in deviceId));
        Assert.ThrowsExactly<GameInputException>(() => automation.InjectGamepadReading(in deviceId, in gamepadState));
        Assert.ThrowsExactly<GameInputException>(() => automation.InjectKeyboardReading(in deviceId, []));
        Assert.ThrowsExactly<GameInputException>(() => automation.InjectMouseReading(in deviceId, in mouseState));
    }

    private sealed unsafe class FakeGameInputHost : IDisposable
    {
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int QueryInterfaceDelegate(IntPtr self, Guid* iid, void** ppvObject);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate uint RefCountDelegate(IntPtr self);

        private readonly QueryInterfaceDelegate _queryInterface;
        private readonly RefCountDelegate _addRef;
        private readonly RefCountDelegate _release;
        private readonly int _queryResult;
        private readonly IntPtr _automationPointer;
        private readonly IntPtr _vtblPtr;
        private int _refCount = 1;

        public FakeGameInputHost(int queryResult, IntPtr automationPointer)
        {
            _queryResult = queryResult;
            _automationPointer = automationPointer;

            _queryInterface = QueryInterfaceImpl;
            _addRef = _ => (uint)Interlocked.Increment(ref _refCount);
            _release = _ => (uint)Interlocked.Decrement(ref _refCount);

            IGameInputVtbl* vtbl = (IGameInputVtbl*)Marshal.AllocHGlobal(sizeof(IGameInputVtbl));
            *vtbl = default;
            vtbl->QueryInterface = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, void**, int>)Marshal.GetFunctionPointerForDelegate(_queryInterface);
            vtbl->AddRef = (delegate* unmanaged[Stdcall]<IntPtr, uint>)Marshal.GetFunctionPointerForDelegate(_addRef);
            vtbl->Release = (delegate* unmanaged[Stdcall]<IntPtr, uint>)Marshal.GetFunctionPointerForDelegate(_release);
            _vtblPtr = (IntPtr)vtbl;

            IntPtr* instance = (IntPtr*)Marshal.AllocHGlobal(sizeof(IntPtr));
            *instance = _vtblPtr;
            Pointer = (IntPtr)instance;
        }

        public IntPtr Pointer { get; }

        public int RefCount => Volatile.Read(ref _refCount);

        public void Dispose()
        {
            Marshal.FreeHGlobal(Pointer);
            Marshal.FreeHGlobal(_vtblPtr);
        }

        private int QueryInterfaceImpl(IntPtr self, Guid* iid, void** ppvObject)
        {
            if (ppvObject is null)
            {
                return unchecked((int)0x80004003);
            }

            if (_queryResult == 0 && *iid == GameInputIids.IGameInputAutomation && _automationPointer != IntPtr.Zero)
            {
                *ppvObject = (void*)_automationPointer;
                return 0;
            }

            *ppvObject = null;
            return _queryResult;
        }
    }

    private sealed unsafe class FakeAutomationComObject : IDisposable
    {
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int QueryInterfaceDelegate(IntPtr self, Guid* iid, void** ppvObject);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate uint RefCountDelegate(IntPtr self);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int AddDeviceDelegate(IntPtr self, GameInputKind supportedInput, AppLocalDeviceId* deviceId);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int RemoveDeviceDelegate(IntPtr self, AppLocalDeviceId* deviceId);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int InjectGamepadReadingDelegate(IntPtr self, AppLocalDeviceId* deviceId, IntPtr state);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int InjectKeyboardReadingDelegate(IntPtr self, AppLocalDeviceId* deviceId, uint keyCount, IntPtr keys);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int InjectMouseReadingDelegate(IntPtr self, AppLocalDeviceId* deviceId, IntPtr state);

        private readonly QueryInterfaceDelegate _queryInterface;
        private readonly RefCountDelegate _addRef;
        private readonly RefCountDelegate _release;
        private readonly AddDeviceDelegate _addDevice;
        private readonly RemoveDeviceDelegate _removeDevice;
        private readonly InjectGamepadReadingDelegate _injectGamepadReading;
        private readonly InjectKeyboardReadingDelegate _injectKeyboardReading;
        private readonly InjectMouseReadingDelegate _injectMouseReading;
        private readonly IntPtr _vtblPtr;
        private int _refCount = 1;

        public FakeAutomationComObject()
        {
            _queryInterface = (_, _, ppv) =>
            {
                if (ppv is not null)
                {
                    *ppv = null;
                }

                return unchecked((int)0x80004002);
            };
            _addRef = _ => (uint)Interlocked.Increment(ref _refCount);
            _release = _ => (uint)Interlocked.Decrement(ref _refCount);
            _addDevice = AddDeviceImpl;
            _removeDevice = RemoveDeviceImpl;
            _injectGamepadReading = InjectGamepadReadingImpl;
            _injectKeyboardReading = InjectKeyboardReadingImpl;
            _injectMouseReading = InjectMouseReadingImpl;

            IGameInputAutomationVtbl* vtbl = (IGameInputAutomationVtbl*)Marshal.AllocHGlobal(sizeof(IGameInputAutomationVtbl));
            *vtbl = default;
            vtbl->QueryInterface = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, void**, int>)Marshal.GetFunctionPointerForDelegate(_queryInterface);
            vtbl->AddRef = (delegate* unmanaged[Stdcall]<IntPtr, uint>)Marshal.GetFunctionPointerForDelegate(_addRef);
            vtbl->Release = (delegate* unmanaged[Stdcall]<IntPtr, uint>)Marshal.GetFunctionPointerForDelegate(_release);
            vtbl->AddDevice = (delegate* unmanaged[Stdcall]<IntPtr, GameInputKind, AppLocalDeviceId*, int>)Marshal.GetFunctionPointerForDelegate(_addDevice);
            vtbl->RemoveDevice = (delegate* unmanaged[Stdcall]<IntPtr, AppLocalDeviceId*, int>)Marshal.GetFunctionPointerForDelegate(_removeDevice);
            vtbl->InjectGamepadReading = (delegate* unmanaged[Stdcall]<IntPtr, AppLocalDeviceId*, IntPtr, int>)Marshal.GetFunctionPointerForDelegate(_injectGamepadReading);
            vtbl->InjectKeyboardReading = (delegate* unmanaged[Stdcall]<IntPtr, AppLocalDeviceId*, uint, IntPtr, int>)Marshal.GetFunctionPointerForDelegate(_injectKeyboardReading);
            vtbl->InjectMouseReading = (delegate* unmanaged[Stdcall]<IntPtr, AppLocalDeviceId*, IntPtr, int>)Marshal.GetFunctionPointerForDelegate(_injectMouseReading);
            _vtblPtr = (IntPtr)vtbl;

            IntPtr* instance = (IntPtr*)Marshal.AllocHGlobal(sizeof(IntPtr));
            *instance = _vtblPtr;
            Pointer = (IntPtr)instance;
        }

        public IntPtr Pointer { get; }

        public int RefCount => Volatile.Read(ref _refCount);

        public int NextResult { get; set; }

        public GameInputKind LastAddedKind { get; private set; }

        public AppLocalDeviceId LastDeviceId { get; private set; }

        public AppLocalDeviceId LastRemovedDeviceId { get; private set; }

        public GameInputGamepadState LastGamepadState { get; private set; }

        public uint LastKeyCount { get; private set; }

        public GameInputKeyState LastKeyState { get; private set; }

        public GameInputMouseState LastMouseState { get; private set; }

        public void Dispose()
        {
            Marshal.FreeHGlobal(Pointer);
            Marshal.FreeHGlobal(_vtblPtr);
        }

        private int AddDeviceImpl(IntPtr self, GameInputKind supportedInput, AppLocalDeviceId* deviceId)
        {
            if (NextResult < 0)
            {
                return NextResult;
            }

            LastAddedKind = supportedInput;
            AppLocalDeviceId created = default;
            created.Value[0] = 0x42;
            *deviceId = created;
            return 0;
        }

        private int RemoveDeviceImpl(IntPtr self, AppLocalDeviceId* deviceId)
        {
            if (NextResult < 0)
            {
                return NextResult;
            }

            LastRemovedDeviceId = *deviceId;
            return 0;
        }

        private int InjectGamepadReadingImpl(IntPtr self, AppLocalDeviceId* deviceId, IntPtr state)
        {
            if (NextResult < 0)
            {
                return NextResult;
            }

            LastDeviceId = *deviceId;
            LastGamepadState = *(GameInputGamepadState*)state;
            return 0;
        }

        private int InjectKeyboardReadingImpl(IntPtr self, AppLocalDeviceId* deviceId, uint keyCount, IntPtr keys)
        {
            if (NextResult < 0)
            {
                return NextResult;
            }

            LastDeviceId = *deviceId;
            LastKeyCount = keyCount;
            LastKeyState = keyCount > 0 ? *(GameInputKeyState*)keys : default;
            return 0;
        }

        private int InjectMouseReadingImpl(IntPtr self, AppLocalDeviceId* deviceId, IntPtr state)
        {
            if (NextResult < 0)
            {
                return NextResult;
            }

            LastDeviceId = *deviceId;
            LastMouseState = *(GameInputMouseState*)state;
            return 0;
        }
    }
}

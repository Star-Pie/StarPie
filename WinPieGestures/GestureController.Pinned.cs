using System;
using System.Runtime.InteropServices;
using System.Windows;

namespace WinPieGestures;

public partial class GestureController
{
    private readonly PinnedWheelState _pinState = new();
    private TriggerConfig? _pinTrigger;
    private string? _activePhysicalMouseButton;
    private string? _pinHeldPhysicalButton;
    private TargetWindowInfo? _pinTarget;
    private long _pinClickVersion = -1;
    private DeepPage? _pinPressedPage;
    private WheelLayer? _pinPressedLayer;
    private long _pinPresentationVersion;
    private PinnedWheelMonitor? _pinMonitor;
    private int _pinExpandedParent = -1;
    private Point _pendingPinnedHoverPoint;
    private long _pinnedPointerVersion = -1;
    private long _pendingPinnedHoverVersion = -1;
    internal Func<Point, (bool Hit, int Sector, int SubSector)>? TestPinnedHitTest { get; set; }

    private bool TryHitPinnedPoint(Point point, out int sector, out int subSector, bool ignoreWindowScale = false)
    {
        var testHit = TestPinnedHitTest?.Invoke(point);
        sector = testHit?.Sector ?? -1;
        subSector = testHit?.SubSector ?? -1;
        return testHit?.Hit ?? (_radialWindow is { IsVisible: true, MainGrid.IsVisible: true } rw
            && rw.TryHitPinnedWheel(point, out sector, out subSector, ignoreWindowScale));
    }

    private void QueuePinnedHover(Point point)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null) return;
        long version;
        lock (_uiUpdateSync)
        {
            if (!_isGestureActive || !_pinState.Enabled) return;
            version = _gestureVersion;
            _lastMovePoint = point;
            _pendingPinnedHoverPoint = point;
            _pinnedPointerVersion = version;
            if (!_pinState.Presented) return;
            if (_pendingPinnedHoverVersion == version) return;
            _pendingPinnedHoverVersion = version;
        }
        try
        {
            dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Render, (Action)(() =>
            {
                Point latest;
                lock (_uiUpdateSync)
                {
                    if (_pendingPinnedHoverVersion != version) return;
                    _pendingPinnedHoverVersion = -1;
                    if (!_isGestureActive || !_pinState.Presented || _gestureVersion != version) return;
                    latest = _pendingPinnedHoverPoint;
                }
                ApplyPinnedHover(latest, version);
            }));
        }
        catch
        {
            lock (_uiUpdateSync)
                if (_pendingPinnedHoverVersion == version) _pendingPinnedHoverVersion = -1;
        }
    }

    private void ApplyPinnedHoverAtPresentation(long version, bool ignoreWindowScale = false)
    {
        Point latest;
        lock (_uiUpdateSync)
            latest = _pinnedPointerVersion == version ? _pendingPinnedHoverPoint : _lastMovePoint;
        ApplyPinnedHover(latest, version, ignoreWindowScale);
        lock (_uiUpdateSync)
            if (_isGestureActive && _pinState.Presented && _gestureVersion == version)
                _interactionSession?.Update(_selectedSectorIndex, _selectedSubSectorIndex, _lastShowSubTier, _lastEscapedState, preservePrimaryTarget: true);
    }

    private void RefreshHoverAfterUiChange(Point fallback, long version)
    {
        if (!_isGestureActive || !IsCurrentGesture(version)) return;
        if (_pinState.Enabled) ApplyPinnedHoverAtPresentation(version);
        else ProcessMove(fallback);
    }

    private void SwitchRadialLayerOnUi(RadialWindow rw, int nextIdx, long version, long request)
    {
        Point pt;
        lock (_uiUpdateSync)
        {
            if (!_isGestureActive || !IsCurrentGesture(version) || !ReferenceEquals(rw, _radialWindow) ||
                request != _layerSwitchSequence) return;
            ResetDeepNavigation();
            System.Threading.Interlocked.Exchange(ref _pinClickVersion, -1);
            _pinExpandedParent = -1;
            pt = (_lastMovePoint != default) ? _lastMovePoint : _startPoint;
        }
        rw.RenderSelectedLayer(nextIdx);
        if (_activeProfile != null)
        {
            PrepareInputRoots(_activeProfile);
            PrepareFixedSession(rw, _activeProfile, version, visible: rw.MainGrid.IsVisible, layerRequest: request);
            _startPoint = rw.ActualPhysicalCenter;
            (_currentDpiScaleX, _currentDpiScaleY) = RadialWindow.GetMonitorDpiScale(_startPoint);
        }
        if (_activeProfile != null && (ConfigManager.CurrentConfig.LockParentSectorOnSubmenu || CaptureReleaseLayer(_activeProfile)?.EffectiveMaxMenuDepth > 2))
            _submenuLock.PrepareGeometry(ConfigManager.CurrentConfig, _activeProfile);
        lock (_uiUpdateSync)
        {
            if (request != _layerSwitchSequence) return;
            _switchingFixedLayer = false;
        }
        if (_isGestureActive && IsCurrentGesture(version))
        {
            if (_activeProfile != null) PreparePortalRoot(rw, _activeProfile, version);
            RefreshHoverAfterUiChange(pt, version);
        }
    }

    private void ApplyPinnedHover(Point point, long version, bool ignoreWindowScale = false)
    {
        if (Application.Current?.Dispatcher.CheckAccess() != true) return;
        lock (_uiUpdateSync)
            if (!_isGestureActive || !_pinState.Presented || _gestureVersion != version) return;
        if (ProcessFixedMove(point) || ProcessDeepMove(point)) return;
        bool hit = TryHitPinnedPoint(point, out int sector, out int subSector, ignoreWindowScale);
        lock (_uiUpdateSync)
        {
            if (!_isGestureActive || !_pinState.Presented || _gestureVersion != version) return;
            if (!hit && _fixedSession is { ExtendedPrimary: >= 0, VisibleDepth: 2 } extended)
            {
                // A hidden secondary cannot receive a pinned hit until the original primary
                // crosses its distance and requests its real children.
                _pinExpandedParent = extended.ExtendedPrimary;
                QueueHighlightUpdate(_pinExpandedParent, -1, false, true, version);
                return;
            }
            bool expanded = _lastShowSubTier;
            if (hit && sector >= 0)
            {
                if (_pinExpandedParent != sector) _pinExpandedParent = -1;
                Point center = _radialWindow?.ActualPhysicalCenter ?? _startPoint;
                double dx = (point.X - center.X) / (_currentDpiScaleX > 0 ? _currentDpiScaleX : 1);
                double dy = (point.Y - center.Y) / (_currentDpiScaleY > 0 ? _currentDpiScaleY : 1);
                double threshold = ConfigManager.CurrentConfig.SubWheelTriggerDistance > 20
                    ? ConfigManager.CurrentConfig.SubWheelTriggerDistance : 95;
                expanded = ConfigManager.CurrentConfig.EnableMultiTier &&
                    (_activeProfile?.GetEffectiveAction(sector)?.InlineSubActions?.Count ?? 0) > 0 &&
                    (subSector >= 0 || _pinExpandedParent == sector || Math.Sqrt(dx * dx + dy * dy) >= threshold);
                if (expanded) _pinExpandedParent = sector;
            }
            // -1 is the core; -2 is no target. Keeping expanded over core/outside suppresses false collapse feedback.
            TrackReturnHover(point, hit ? sector : -2, hit ? subSector : -1);
            QueueHighlightUpdate(hit ? sector : -2, hit ? subSector : -1, false, expanded, version);
        }
    }

    private void BeginPinnedPresentation(long version)
    {
        _pinTrigger = _activeTrigger?.Clone();
        _pinHeldPhysicalButton = _activePhysicalMouseButton ?? _pinTrigger?.MouseButton;
        _pinTarget = _currentWheelFocusSession?.TargetInfo ?? _keyboardMatchingTarget;
        _pinTarget ??= WheelFocusSwitcher.ResolveTarget(_startPoint);
        if (_pinTarget.Hwnd == IntPtr.Zero || !WheelFocusSwitcher.IsTargetValid(_pinTarget))
        {
            CancelGestureTracking("InvalidPinnedTarget");
            return;
        }
        // Keyboard and mouse confirmations share the same guarded execution path.
        _currentWheelFocusSession ??= new WheelFocusSession(_pinTarget, _startPoint);
        _pinPresentationVersion = version;
        _pinState.Present();
        _pinMonitor?.Dispose();
        _pinMonitor = new PinnedWheelMonitor(_pinTarget.Hwnd, () =>
        {
            if (_pinState.Presented && IsCurrentGesture(version)) CancelGestureTracking("PinnedTargetChanged");
        });
    }

    private void EndPinnedTracking()
    {
        ClearPinnedArrowSession();
        var originalTrigger = _pinTrigger ?? _activeTrigger;
        string? heldMouse = originalTrigger?.TriggerType == "Mouse"
            ? (_pinHeldPhysicalButton ?? originalTrigger.MouseButton ?? ConfigManager.CurrentConfig.TriggerButton ?? "RightButton")
            : null;
        if (!_pinState.EndWithMouseRelease(heldMouse)) return;
        _pinHeldPhysicalButton = null;
        _pinClickVersion = -1;
        _pinPressedPage = null;
        _pinPressedLayer = null;
        _pinExpandedParent = -1;
        _pinTrigger = null;
        _pinTarget = null;
        var monitor = _pinMonitor;
        _pinMonitor = null;
        if (monitor != null) DispatchUi(monitor.Dispose);
    }

    private void PinnedConfigurationChanged()
    {
        if (!_pinState.Enabled) return;
        long version = GetCurrentGestureVersion();
        DispatchUi(() =>
        {
            if (_pinState.Enabled && IsCurrentGesture(version)) CancelGestureTracking("PinnedConfigurationChanged");
        });
    }

    private bool HandlePinnedKeyDown(GlobalKeyEventArgs e)
    {
        if (_pinState.OwnsKeyUp(e.VkCode)) { e.Handled = true; return true; }
        if (!_pinState.Enabled || !_isGestureActive) return false;
        if (e.VkCode == 27)
        {
            _pinState.OwnKeyUp(e.VkCode);
            CancelGestureTracking("PinnedEscape");
            e.Handled = true;
            return true;
        }
        var trigger = _pinTrigger ?? _activeTrigger;
        if (trigger?.TriggerType != "Keyboard" || !MatchesPinnedTrigger(trigger, ProfileTriggerSignature.ForKeyboard(e.VkCode, e.Modifiers))) return false;
        if (_pinState.TriggerReleased)
        {
            _pinState.OwnKeyUp(e.VkCode);
            CancelGestureTracking("PinnedTriggerAgain");
        }
        e.Handled = true; // Auto-repeat before the first physical release is not a second invocation.
        return true;
    }

    private bool HandlePinnedMouse(RawMouseEventArgs e)
    {
        var original = _pinTrigger ?? _activeTrigger;
        string? originalHeldButton = original?.TriggerType == "Mouse"
            ? (_pinHeldPhysicalButton ?? original.MouseButton ?? ConfigManager.CurrentConfig.TriggerButton ?? "RightButton")
            : null;
        var release = !e.IsButtonDown ? _pinState.TakeMouseUp(e.MouseButton, originalHeldButton, _isGestureActive) : PinnedMouseRelease.None;
        if (release != PinnedMouseRelease.None)
        {
            _mouseHook.ForgetActiveTrigger(e.MouseButton);
            if (release == PinnedMouseRelease.Original)
            {
                _mouseTriggerDown = false;
                CancelLongPressTimer();
                e.Handled = true;
                return true;
            }
            long version = e.MouseButton == "LeftButton" ? System.Threading.Interlocked.Exchange(ref _pinClickVersion, -1) : -1;
            Point position = e.Position; // Hook args are reused, never retain them in a callback.
            if (e.MouseButton == "LeftButton" && version >= 0)
            {
                var pressedPage = System.Threading.Interlocked.Exchange(ref _pinPressedPage, null);
                var pressedLayer = System.Threading.Interlocked.Exchange(ref _pinPressedLayer, null);
                var fixedPress = System.Threading.Interlocked.Exchange(ref _fixedPress, null);
                long epoch = _portalPressedEpoch;
                Point pressedPoint = _portalPressedPoint;
                DispatchUi(() =>
                {
                    if (epoch != _portalVisualEpoch || !ReferenceEquals(pressedPage, _deepPage) ||
                        !ReferenceEquals(pressedLayer, CaptureReleaseLayer(_activeProfile))) return;
                    ConfirmPinnedPress(position, version, fixedPress, pressedPoint);
                });
            }
            e.Handled = true;
            return true;
        }
        if (!_pinState.Presented || !e.IsButtonDown) return false;
        _pinState.OwnMouseUp(e.MouseButton);
        e.Handled = true;
        var trigger = _pinTrigger;
        if (trigger?.TriggerType == "Mouse" && e.MouseButton != "LeftButton" &&
            MatchesPinnedTrigger(trigger, ProfileTriggerSignature.ForMouse(e.MouseButton, KeyboardHook.GetCurrentModifiers())) && _pinState.TriggerReleased)
        {
            CancelGestureTracking("PinnedTriggerAgain");
            return true;
        }
        Point positionAtDown = e.Position;
        long downVersion = GetCurrentGestureVersion();
        if (e.MouseButton == "LeftButton")
        {
            _pinClickVersion = downVersion;
            _portalPressedEpoch = _portalVisualEpoch;
            _portalPressedPoint = positionAtDown;
            _pinPressedPage = _deepPage;
            _pinPressedLayer = CaptureReleaseLayer(_activeProfile);
            lock (_uiUpdateSync)
            {
                _fixedPress = null;
                if (_fixedSession is { } session && session.IsOuterPoint(positionAtDown))
                {
                    var hit = session.Hit(positionAtDown);
                    _fixedPress = new(session, session.WasVisible(hit) ? hit : default);
                }
            }
        }
        if (e.MouseButton == "LeftButton" && _portalDepth > 1) return true;
        DispatchUi(() =>
        {
            if (!_pinState.Presented || !IsCurrentGesture(downVersion) || (_fixedSession is { } session && session.IsOuterPoint(positionAtDown) ? session.Hit(positionAtDown) != default :
                _deepPage?.Frame.ContainsWheel(positionAtDown) ?? TryHitPinnedPoint(positionAtDown, out _, out _))) return;
            lock (_uiUpdateSync)
                if (_isGestureActive && _pinState.Presented && _gestureVersion == downVersion)
                    CancelGestureTracking("PinnedOutsideClick");
        });
        return true;
    }

    private bool MatchesPinnedTrigger(TriggerConfig trigger, ProfileTriggerSignature signature) =>
        _activeActivation?.IsDedicated == true ? _activeActivation.Signature == signature :
        ProfileTriggerRouter.MatchesLegacy(trigger, signature);

    private bool DrainPinnedKey(uint key, bool down) => down ? _pinState.OwnsKeyUp(key) : _pinState.ConsumeKeyUp(key);

    private static bool IsExecutablePinnedAction(ActionItem? action) => WinPieGestures.Plugins.PluginInteractionSession.IsExecutableAction(action);

    private void ConfirmPinnedSelection(Point point, long version) => ConfirmPinnedPress(point, version, null);

    private void ConfirmPinnedPress(Point point, long version, FixedPress? fixedPress, Point? pressedPoint = null)
    {
        if (!_pinState.Presented || !IsCurrentGesture(version)) return;
        if (_mouseHook.IsPaused || _activeActivation?.IsLayerAvailable == false || _pinTarget == null ||
            !WheelFocusSwitcher.IsTargetValid(_pinTarget) || WheelFocusSwitcher.GetForegroundWindowSafe() != _pinTarget.Hwnd)
        {
            lock (_uiUpdateSync)
                if (_isGestureActive && _pinState.Presented && _gestureVersion == version)
                    CancelGestureTracking("PinnedTargetInvalid");
            return;
        }
        if (ConfirmPortalPoint(point, released: false, pressedPoint, fixedPress)) return;
        if (ConfirmFixedSelection(point, fixedPress) || ConfirmDeepSelection(point, version)) return;
        ApplyPinnedHover(point, version);
        bool hit = TryHitPinnedPoint(point, out int hitSector, out int hitSubSector);
        if (hit && hitSubSector >= 0 && _radialWindow is { } window &&
            TryEnterSecondLevelBranch(window, hitSector, hitSubSector, point, version)) return;
        lock (_uiUpdateSync)
        {
            if (!_isGestureActive || !_pinState.Presented || _gestureVersion != version) return;
            if (!hit)
            {
                CancelGestureTracking("PinnedOutsideGeometry");
                return;
            }
            if (_deepReturned) return;
            _selectedSectorIndex = hitSector;
            _selectedSubSectorIndex = hitSubSector;
            bool hasAction = TryResolveReleasedAction(_activeProfile, CaptureReleaseLayer(_activeProfile), _selectedSectorIndex,
                _selectedSubSectorIndex, false, false, out var action) && IsExecutablePinnedAction(action);
            if (!hasAction)
            {
                // A configured primary action remains clickable when it also owns child actions.
                // Only an actionless parent is navigation-only; hovering still expands either kind.
                if (_selectedSectorIndex >= 0 && _selectedSubSectorIndex < 0 && ConfigManager.CurrentConfig.EnableMultiTier &&
                    _activeProfile?.GetEffectiveAction(_selectedSectorIndex)?.InlineSubActions?.Count > 0)
                {
                    _pinExpandedParent = _selectedSectorIndex;
                    QueueHighlightUpdate(_selectedSectorIndex, -1, false, true, version);
                }
                return;
            }
            // CompleteMouseTriggerRelease owns hide-before-enqueue, target checks, interaction completion and layer snapshot.
            // An explicit hit on rendered geometry is not a hover-locked release from another parent.
            _submenuLock.Reset();
            _suppressPrimaryOnRelease = false;
            _mouseTriggerDown = true;
            CompleteMouseTriggerRelease(point, _pinTrigger?.MouseButton ?? "RightButton", _activeActivation);
        }
    }
}

// Installed only while a pinned wheel is visible; event-driven, no timer or process polling.
internal sealed class PinnedWheelMonitor : IDisposable
{
    private delegate void WinEventProc(nint hook, uint evt, nint hwnd, int objectId, int childId, uint threadId, uint time);
    [DllImport("user32.dll")] private static extern nint SetWinEventHook(uint min, uint max, nint module, WinEventProc proc, uint pid, uint tid, uint flags);
    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(nint hook);
    private readonly WinEventProc _callback;
    private nint _foreground, _destroy;
    public PinnedWheelMonitor(nint target, Action changed) : this(target, _ => changed()) { }
    internal PinnedWheelMonitor(nint target, Action<uint> changed)
    {
        _callback = (_, evt, hwnd, objectId, _, _, time) =>
        {
            if ((evt == 3 && hwnd != target) || (evt == 0x8001 && hwnd == target && objectId == 0)) changed(time);
        };
        _foreground = SetWinEventHook(3, 3, 0, _callback, 0, 0, 0);
        _destroy = SetWinEventHook(0x8001, 0x8001, 0, _callback, 0, 0, 0);
        if (_foreground == 0 || _destroy == 0) { Dispose(); throw new InvalidOperationException("Pinned wheel monitoring unavailable."); }
    }
    public void Dispose()
    {
        if (_foreground != 0) { UnhookWinEvent(_foreground); _foreground = 0; }
        if (_destroy != 0) { UnhookWinEvent(_destroy); _destroy = 0; }
    }
}

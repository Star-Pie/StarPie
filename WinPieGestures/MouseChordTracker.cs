using System;

namespace WinPieGestures;

internal enum ChordDownResult
{
	Ignore,
	PassThroughFirst,
	TriggerChord
}

internal enum ChordUpResult
{
	Ignore,
	ReleaseAndSwallow,
	ReleaseAndPassThrough,
	SwallowOwnedRemainder
}

/// <summary>
/// Hook-thread deterministic state machine for bidirectional Left+Right mouse chord
/// activation. The first button down/up is always passed through to preserve zero-latency
/// native click/drag behavior; only the second button down/up is owned and swallowed.
/// </summary>
internal sealed class MouseChordTracker
{
	private bool _leftDown;
	private bool _rightDown;
	private string? _firstButton;
	private long _firstDownTickMs;
	private double _firstX;
	private double _firstY;
	private bool _firstMovedTooFar;
	private bool _chordActive;
	private string? _ownedSecondButton;
	private string? _passthroughFirstButton;
	private string? _pendingOwnedSecondUpButton;

	internal bool IsChordActive => _chordActive;
	internal string? OwnedSecondButton => _ownedSecondButton;
	internal string? PendingOwnedSecondUpButton => _pendingOwnedSecondUpButton;

	internal static bool IsChordParticipant(string? button) =>
		string.Equals(button, "LeftButton", StringComparison.OrdinalIgnoreCase) ||
		string.Equals(button, "RightButton", StringComparison.OrdinalIgnoreCase);

	internal void TrackPhysicalButton(string button, bool isDown)
	{
		if (string.Equals(button, "LeftButton", StringComparison.OrdinalIgnoreCase))
			_leftDown = isDown;
		else if (string.Equals(button, "RightButton", StringComparison.OrdinalIgnoreCase))
			_rightDown = isDown;
		else
			return;

		if (!_leftDown && !_rightDown)
		{
			_firstButton = null;
			_firstMovedTooFar = false;
		}
	}

	internal void OnMouseMove(double x, double y, int moveTolerancePx)
	{
		if (_chordActive || _firstButton == null || _firstMovedTooFar) return;
		double dx = x - _firstX;
		double dy = y - _firstY;
		double maxSq = (double)moveTolerancePx * moveTolerancePx;
		if (dx * dx + dy * dy > maxSq)
			_firstMovedTooFar = true;
	}

	internal bool TryConsumeOwnedSecondUp(string button)
	{
		if (_pendingOwnedSecondUpButton == null ||
			!string.Equals(button, _pendingOwnedSecondUpButton, StringComparison.OrdinalIgnoreCase))
		{
			return false;
		}
		_pendingOwnedSecondUpButton = null;
		TrackPhysicalButton(button, isDown: false);
		return true;
	}

	internal ChordDownResult OnButtonDown(
		string button,
		double x,
		double y,
		long tickMs,
		int chordWindowMs,
		int moveTolerancePx,
		Func<bool> canStartChord)
	{
		bool isLeft = string.Equals(button, "LeftButton", StringComparison.OrdinalIgnoreCase);
		bool isRight = !isLeft && string.Equals(button, "RightButton", StringComparison.OrdinalIgnoreCase);
		if (!isLeft && !isRight) return ChordDownResult.Ignore;

		bool otherDown = isLeft ? _rightDown : _leftDown;
		bool selfWasDown = isLeft ? _leftDown : _rightDown;
		string normalized = isLeft ? "LeftButton" : "RightButton";

		if (isLeft) _leftDown = true;
		else _rightDown = true;

		if (_chordActive || selfWasDown) return ChordDownResult.Ignore;

		if (!otherDown)
		{
			_firstButton = normalized;
			_firstDownTickMs = tickMs;
			_firstX = x;
			_firstY = y;
			_firstMovedTooFar = false;
			return ChordDownResult.PassThroughFirst;
		}

		// Opposite button is already down: evaluate chord window, displacement, and routing eligibility.
		long elapsed = tickMs - _firstDownTickMs;
		double dx = x - _firstX;
		double dy = y - _firstY;
		double maxSq = (double)moveTolerancePx * moveTolerancePx;
		if (elapsed < 0 || elapsed > chordWindowMs || _firstMovedTooFar || dx * dx + dy * dy > maxSq)
			return ChordDownResult.Ignore;

		if (!canStartChord())
			return ChordDownResult.Ignore;

		_chordActive = true;
		_ownedSecondButton = normalized;
		_passthroughFirstButton = _firstButton ?? (isLeft ? "RightButton" : "LeftButton");
		return ChordDownResult.TriggerChord;
	}

	internal void AbortChordActivation()
	{
		_chordActive = false;
		_ownedSecondButton = null;
		_passthroughFirstButton = null;
	}

	internal void ForgetActiveChord(string button)
	{
		if (string.Equals(button, _pendingOwnedSecondUpButton, StringComparison.OrdinalIgnoreCase))
			_pendingOwnedSecondUpButton = null;

		if (_chordActive &&
			(string.Equals(button, _ownedSecondButton, StringComparison.OrdinalIgnoreCase) ||
			 string.Equals(button, _passthroughFirstButton, StringComparison.OrdinalIgnoreCase)))
		{
			_chordActive = false;
			_ownedSecondButton = null;
			_passthroughFirstButton = null;
		}
	}

	internal ChordUpResult OnButtonUp(string button)
	{
		if (!IsChordParticipant(button)) return ChordUpResult.Ignore;

		if (string.Equals(button, _pendingOwnedSecondUpButton, StringComparison.OrdinalIgnoreCase))
		{
			_pendingOwnedSecondUpButton = null;
			TrackPhysicalButton(button, isDown: false);
			return ChordUpResult.SwallowOwnedRemainder;
		}

		bool wasActive = _chordActive;
		bool matchesOwnedSecond = wasActive && string.Equals(button, _ownedSecondButton, StringComparison.OrdinalIgnoreCase);
		bool matchesPassthroughFirst = wasActive && string.Equals(button, _passthroughFirstButton, StringComparison.OrdinalIgnoreCase);

		if (matchesOwnedSecond)
		{
			_chordActive = false;
			_ownedSecondButton = null;
			_passthroughFirstButton = null;
			TrackPhysicalButton(button, isDown: false);
			return ChordUpResult.ReleaseAndSwallow;
		}

		if (matchesPassthroughFirst)
		{
			// First button was passed through on DOWN, so its UP must also pass through.
			// Keep ownership of the second button's pending UP so it is still swallowed.
			_pendingOwnedSecondUpButton = _ownedSecondButton;
			_chordActive = false;
			_ownedSecondButton = null;
			_passthroughFirstButton = null;
			TrackPhysicalButton(button, isDown: false);
			return ChordUpResult.ReleaseAndPassThrough;
		}

		TrackPhysicalButton(button, isDown: false);
		return ChordUpResult.Ignore;
	}
}

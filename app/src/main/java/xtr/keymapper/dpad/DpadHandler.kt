package xtr.keymapper.dpad

import android.os.Handler
import xtr.keymapper.keymap.element.Dpad
import xtr.keymapper.server.IInputInterface
import xtr.keymapper.server.InputService

/**
 * Turns the four mapped direction keys into one continuous virtual-joystick touch.
 *
 * The first pressed direction starts a finger at the joystick center and then moves
 * that same pointer toward the requested direction. Further key changes only move
 * the existing pointer; releasing the final direction ends the touch at its last
 * position.
 */
class DpadHandler(
    dpad: Dpad,
    private val pointerId: Int,
    private val mHandler: Handler?,
    private val delayMillis: Int
) {
    private val centerX = dpad.xOfCenter
    private val centerY = dpad.yOfCenter
    private val radius = dpad.radius

    private val keyUpCode = dpad.keycodes.Up
    private val keyDownCode = dpad.keycodes.Down
    private val keyLeftCode = dpad.keycodes.Left
    private val keyRightCode = dpad.keycodes.Right

    private var keyUpPressed = false
    private var keyDownPressed = false
    private var keyLeftPressed = false
    private var keyRightPressed = false
    private var touchActive = false
    private var lastX = centerX
    private var lastY = centerY

    private lateinit var input: IInputInterface
    private val injectionLock = Any()
    private var generation = 0

    internal fun cancelPendingEvents() {
        // Invalidate queued DOWN/MOVE/UP callbacks first. If a touch was already
        // started, release it synchronously so a profile reload or service stop
        // cannot leave the game's virtual joystick permanently pressed.
        val releasePosition = synchronized(injectionLock) {
            generation++
            if (touchActive) lastX to lastY else null
        }
        releasePosition?.let { (x, y) ->
            try {
                input.injectEvent(x, y, InputService.UP, pointerId)
            } catch (_: Exception) {
                // The input service may already be shutting down.
            }
        }
        keyUpPressed = false
        keyDownPressed = false
        keyLeftPressed = false
        keyRightPressed = false
        touchActive = false
        lastX = centerX
        lastY = centerY
    }

    fun setInterface(input: IInputInterface) {
        this.input = input
    }

    @Synchronized
    fun handleEvent(key: String, action: Int) {
        val pressed = action == InputService.DOWN
        when (key) {
            keyUpCode -> {
                if (keyUpPressed == pressed) return
                keyUpPressed = pressed
            }
            keyDownCode -> {
                if (keyDownPressed == pressed) return
                keyDownPressed = pressed
            }
            keyLeftCode -> {
                if (keyLeftPressed == pressed) return
                keyLeftPressed = pressed
            }
            keyRightCode -> {
                if (keyRightPressed == pressed) return
                keyRightPressed = pressed
            }
            else -> return
        }

        updateJoystick()
    }

    private fun updateJoystick() {
        val horizontal = (if (keyRightPressed) 1 else 0) -
                (if (keyLeftPressed) 1 else 0)
        val vertical = (if (keyDownPressed) 1 else 0) -
                (if (keyUpPressed) 1 else 0)

        if (horizontal == 0 && vertical == 0) {
            if (touchActive) {
                // Release where the virtual finger currently is; do not drag it back
                // through the center before lifting it.
                sendDpadEvent(lastX, lastY, InputService.UP)
                touchActive = false
            }
            return
        }

        val targetX = centerX + horizontal * radius
        val targetY = centerY + vertical * radius

        if (!touchActive) {
            // A joystick drag must begin at its center before moving outward.
            sendDpadEvent(centerX, centerY, InputService.DOWN)
            touchActive = true
        }

        lastX = targetX
        lastY = targetY
        sendDpadEvent(lastX, lastY, InputService.MOVE)
    }

    private fun sendDpadEvent(x: Float, y: Float, action: Int) {
        val pendingGeneration = synchronized(injectionLock) { generation }
        val sendEvent = Runnable {
            synchronized(injectionLock) {
                if (generation == pendingGeneration) {
                    input.injectEvent(x, y, action, pointerId)
                }
            }
        }

        // Use the same delay for every event. Handler preserves their enqueue order,
        // keeping DOWN -> MOVE -> MOVE... -> UP as one continuous touch sequence.
        val delay = delayMillis.coerceAtLeast(0).toLong()
        if (mHandler != null) {
            mHandler.postDelayed(sendEvent, delay)
        } else {
            sendEvent.run()
        }
    }
}

package xtr.keymapper.server

import android.net.LocalServerSocket
import android.net.LocalSocket
import android.system.Os
import android.util.Log
import android.content.Context
import android.util.Base64
import xtr.keymapper.keymap.KeymapProfiles
import xtr.keymapper.InputEventCodes
import xtr.keymapper.InputEventLabels
import java.io.File
import java.io.BufferedReader
import java.io.IOException
import java.security.SecureRandom
import java.security.MessageDigest
import java.util.concurrent.atomic.AtomicBoolean

/**
 * Authenticated ADB-forwarded input channel for the Windows companion.
 *
 * Wire protocol (UTF-8, one command per line):
 * AUTH <token>
 * KEY <linux-evdev-code> DOWN|UP
 * MOUSE <linux-evdev-code> <integer-value>
 * RELEASE
 *
 * The abstract local socket is reachable through "adb forward" only. A short-lived
 * token adds a second check and is written for the ADB shell user to read.
 */
internal class HostInputBridge(
    private val context: Context,
    private val inputService: InputService,
    private val onStopped: (() -> Unit)? = null,
) {
    private val running = AtomicBoolean(false)
    private val random = SecureRandom()
    private val token = ByteArray(32).also(random::nextBytes).joinToString("") { "%02x".format(it) }
    private val tokenFile = File(TOKEN_PATH)
    @Volatile private var server: LocalServerSocket? = null
    @Volatile private var activeClient: LocalSocket? = null
    private val pressedKeys = linkedSetOf<Int>()
    private val pressedButtons = linkedSetOf<Int>()

    fun start() {
        if (!running.compareAndSet(false, true)) return
        try {
            tokenFile.writeText(token)
            Os.chmod(TOKEN_PATH, 0x1A4) // 0644: adb shell can read; token is ephemeral.
            Thread(::acceptLoop, "xtmapper-host-input").apply { isDaemon = true }.start()
            Log.i(TAG, "Host input bridge starting on abstract socket $SOCKET_NAME")
        } catch (t: Throwable) {
            running.set(false)
            tokenFile.delete()
            throw t
        }
    }

    private fun acceptLoop() {
        try {
            LocalServerSocket(SOCKET_NAME).use { localServer ->
                server = localServer
                while (running.get()) {
                    val client = try { localServer.accept() } catch (t: Throwable) {
                        if (running.get()) Log.w(TAG, "Host bridge accept failed", t)
                        break
                    }
                    activeClient = client
                    try {
                        handleClient(client)
                    } catch (t: Throwable) {
                        if (running.get()) Log.w(TAG, "Host bridge client disconnected", t)
                    } finally {
                        releaseAll()
                        try { client.close() } catch (_: Exception) {}
                        activeClient = null
                    }
                }
            }
        } catch (t: Throwable) {
            if (running.get()) Log.e(TAG, "Host input bridge stopped unexpectedly", t)
        } finally {
            running.set(false)
            tokenFile.delete()
            onStopped?.invoke()
        }
    }

    private fun handleClient(client: LocalSocket) {
        val reader = client.inputStream.bufferedReader(Charsets.UTF_8)
        val writer = client.outputStream.bufferedWriter(Charsets.UTF_8)
        val first = readBoundedLine(reader) ?: return
        if (first != "AUTH $token") {
            writer.write("ERR auth\n")
            writer.flush()
            return
        }
        writer.write("OK 1\n")
        writer.flush()

        while (running.get() && !client.isClosed) {
            val line = readBoundedLine(reader) ?: break
            val parts = line.trim().split(Regex("\\s+"))
            if (parts.isEmpty()) continue
            try {
                when (parts[0]) {
                    "KEY" -> {
                        require(parts.size == 3)
                        val code = parts[1].toInt()
                        val pressed = when (parts[2]) { "DOWN" -> true; "UP" -> false; else -> error("invalid key state") }
                        handleKey(code, pressed)
                    }
                    "MOUSE" -> {
                        require(parts.size == 3)
                        val code = parts[1].toInt()
                        val value = parts[2].toInt().coerceIn(-32768, 32767)
                        handleMouse(code, value)
                    }
                    "RELEASE" -> { require(parts.size == 1); releaseAll() }
                    "PROFILE_LIST" -> {
                        require(parts.size == 1)
                        val profiles = KeymapProfiles(context).sharedPref.all
                            .filter { (name, value) ->
                                !name.startsWith("designated_profile_") &&
                                    name != KeymapProfiles.KEY_LAST_SELECTED_PROFILE && value is Set<*>
                            }.toSortedMap()
                        writer.write("PROFILE_COUNT ${profiles.size}\n")
                        profiles.forEach { (name, value) ->
                            @Suppress("UNCHECKED_CAST")
                            val lines = value as Set<String>
                            val packageName = lines.firstOrNull { it.startsWith("APPLICATION ") }
                                ?.substringAfter("APPLICATION ").orEmpty()
                            val encodedName = Base64.encodeToString(name.toByteArray(Charsets.UTF_8), Base64.NO_WRAP)
                            val encodedPackage = if (packageName.isBlank()) "-" else Base64.encodeToString(packageName.toByteArray(Charsets.UTF_8), Base64.NO_WRAP)
                            writer.write("PROFILE $encodedName $encodedPackage ${if (lines.contains("ENABLED")) 1 else 0}\n")
                        }
                        writer.write("END\n")
                        writer.flush()
                    }
                    "PROFILE_GET" -> {
                        require(parts.size == 2)
                        val name = String(Base64.decode(parts[1], Base64.DEFAULT), Charsets.UTF_8)
                        require(name.isNotBlank() && name.length <= 100)
                        val lines = KeymapProfiles(context).sharedPref.getStringSet(name, null)
                            ?: error("profile not found")
                        val payload = lines.sorted().joinToString("\n")
                        val revision = MessageDigest.getInstance("SHA-256")
                            .digest(payload.toByteArray(Charsets.UTF_8))
                            .joinToString("") { "%02x".format(it) }
                        val encoded = Base64.encodeToString(payload.toByteArray(Charsets.UTF_8), Base64.NO_WRAP)
                        writer.write("PROFILE_DATA $revision $encoded\nEND\n")
                        writer.flush()
                    }
                    "PROFILE_SAVE" -> {
                        require(parts.size == 8)
                        val name = String(Base64.decode(parts[1], Base64.DEFAULT), Charsets.UTF_8)
                        val packageName = String(Base64.decode(parts[2], Base64.DEFAULT), Charsets.UTF_8)
                        require(name.isNotBlank() && name.length <= 100 &&
                            name != KeymapProfiles.KEY_LAST_SELECTED_PROFILE &&
                            !name.startsWith("designated_profile_"))
                        require(packageName.matches(Regex("[A-Za-z0-9_.]+")))
                        val enabled = parts[3] == "1"
                        require(parts[3] == "0" || enabled)
                        val width = parts[4].toInt().coerceIn(0, 20000)
                        val height = parts[5].toInt().coerceIn(0, 20000)
                        val expectedRevision = parts[6]
                        require(expectedRevision.matches(Regex("[0-9a-f]{64}")))
                        val profiles = KeymapProfiles(context)
                        val currentLines = profiles.sharedPref.getStringSet(name, null)
                            ?: error("profile not found")
                        val currentPayload = currentLines.sorted().joinToString("\n")
                        val currentRevision = MessageDigest.getInstance("SHA-256")
                            .digest(currentPayload.toByteArray(Charsets.UTF_8))
                            .joinToString("") { "%02x".format(it) }
                        require(currentRevision == expectedRevision) { "profile changed; reload before saving" }
                        val payload = String(Base64.decode(parts[7], Base64.DEFAULT), Charsets.UTF_8)
                        require(payload.length <= MAX_PROFILE_LENGTH)
                        val lines = ArrayList<String?>()
                        if (payload.isNotEmpty()) payload.split('\n').forEach { line ->
                            require(line.length <= 512 && !line.contains('\r'))
                            if (line.isNotBlank()) lines.add(line)
                        }
                        require(profiles.saveProfile(name, lines, packageName, enabled, width, height))
                        inputService.reloadKeymap()
                        writer.write("OK PROFILE_SAVED\n")
                        writer.flush()
                    }
                    else -> error("unknown command")
                }
            } catch (t: Throwable) {
                Log.w(TAG, "Rejected host input command", t)
                writer.write("ERR command\n")
                writer.flush()
            }
        }
    }

    private fun readBoundedLine(reader: BufferedReader): String? {
        val line = StringBuilder()
        while (true) {
            val next = reader.read()
            if (next == -1) return if (line.isEmpty()) null else line.toString()
            if (next == '\n'.code) return line.toString().trimEnd('\r')
            if (line.length >= MAX_COMMAND_LENGTH) throw IOException("Host bridge command exceeded the size limit")
            line.append(next.toChar())
        }
    }

    @Synchronized
    private fun handleKey(code: Int, pressed: Boolean) {
        val label = InputEventLabels.label(InputEventCodes.EV_KEY, code) ?: return
        if (pressed) {
            if (pressedKeys.add(code)) inputService.dispatchHostKey(label, InputService.DOWN)
        } else if (pressedKeys.remove(code)) {
            inputService.dispatchHostKey(label, InputService.UP)
        }
    }

    @Synchronized
    private fun handleMouse(code: Int, value: Int) {
        when (code) {
            InputEventCodes.BTN_MOUSE, InputEventCodes.BTN_RIGHT,
            InputEventCodes.BTN_MIDDLE, InputEventCodes.BTN_SIDE,
            InputEventCodes.BTN_EXTRA -> {
                if (value == 1) {
                    if (pressedButtons.add(code)) inputService.dispatchHostMouseEvent(code, InputService.DOWN)
                } else if (value == 0) {
                    if (pressedButtons.remove(code)) inputService.dispatchHostMouseEvent(code, InputService.UP)
                }
            }
            InputEventCodes.REL_X, InputEventCodes.REL_Y, InputEventCodes.REL_WHEEL ->
                inputService.dispatchHostMouseEvent(code, value)
            else -> error("mouse code not allowed")
        }
    }

    @Synchronized
    private fun releaseAll() {
        pressedKeys.toList().forEach { code ->
            InputEventLabels.label(InputEventCodes.EV_KEY, code)?.let {
                inputService.dispatchHostKey(it, InputService.UP)
            }
        }
        pressedKeys.clear()
        pressedButtons.toList().forEach { inputService.dispatchHostMouseEvent(it, InputService.UP) }
        pressedButtons.clear()
    }

    fun stop() {
        if (!running.compareAndSet(true, false)) return
        try { activeClient?.close() } catch (_: Exception) {}
        try { server?.close() } catch (_: Exception) {}
        tokenFile.delete()
    }

    companion object {
        const val SOCKET_NAME = "xtmapper-input"
        const val TOKEN_PATH = "/data/local/tmp/xtmapper-input.token"
        private const val MAX_COMMAND_LENGTH = 262144\n        private const val MAX_PROFILE_LENGTH = 196608
        private const val TAG = "XtMapperHostBridge"
    }
}

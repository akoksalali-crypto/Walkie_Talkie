package com.iptalker.android.service

import java.security.MessageDigest
import java.security.SecureRandom
import javax.crypto.Cipher
import javax.crypto.spec.GCMParameterSpec
import javax.crypto.spec.SecretKeySpec

/**
 * AES-256-GCM encryption and room-tag derivation, byte-for-byte compatible with Windows IPTalker.
 * Wire layout: [12B nonce][16B GCM tag][N B ciphertext]
 */
class AudioCrypto(secret: String? = null) {
    private val lock = Any()
    private val rng = SecureRandom()

    @Volatile
    private var keySpec: SecretKeySpec? = null

    @Volatile
    var roomTag: String = "OPEN"
        private set

    val isEnabled: Boolean
        get() = keySpec != null

    init {
        updateSecret(secret)
    }

    fun updateSecret(secret: String?) {
        synchronized(lock) {
            val trimmed = secret?.trim().orEmpty()
            if (trimmed.isEmpty()) {
                keySpec = null
                roomTag = "OPEN"
                return
            }

            val sha = MessageDigest.getInstance("SHA-256")
            val keyBytes = sha.digest(("IPTalker::$trimmed").toByteArray(Charsets.UTF_8))
            keySpec = SecretKeySpec(keyBytes, "AES")

            val tagBytes = sha.digest(("IPTalkerTag::$trimmed").toByteArray(Charsets.UTF_8))
            roomTag = buildString(8) {
                for (i in 0 until 4) {
                    append(String.format("%02X", tagBytes[i].toInt() and 0xFF))
                }
            }
        }
    }

    fun encrypt(plaintext: ByteArray): ByteArray {
        val spec = keySpec ?: return plaintext
        val nonce = ByteArray(NONCE_SIZE)
        rng.nextBytes(nonce)

        val cipher = Cipher.getInstance("AES/GCM/NoPadding")
        cipher.init(Cipher.ENCRYPT_MODE, spec, GCMParameterSpec(TAG_SIZE * 8, nonce))
        // Java outputs [ciphertext || tag]
        val ctAndTag = cipher.doFinal(plaintext)
        val ctLen = ctAndTag.size - TAG_SIZE

        // Windows IPTalker expects [nonce || tag || ciphertext]
        val out = ByteArray(NONCE_SIZE + TAG_SIZE + ctLen)
        System.arraycopy(nonce, 0, out, 0, NONCE_SIZE)
        System.arraycopy(ctAndTag, ctLen, out, NONCE_SIZE, TAG_SIZE)
        System.arraycopy(ctAndTag, 0, out, NONCE_SIZE + TAG_SIZE, ctLen)
        return out
    }

    fun decrypt(payload: ByteArray): ByteArray? {
        val spec = keySpec ?: return payload
        if (payload.size < NONCE_SIZE + TAG_SIZE) return null

        val nonce = payload.copyOfRange(0, NONCE_SIZE)
        val tag = payload.copyOfRange(NONCE_SIZE, NONCE_SIZE + TAG_SIZE)
        val ctLen = payload.size - NONCE_SIZE - TAG_SIZE

        // Reorder to Java's expected [ciphertext || tag]
        val ctAndTag = ByteArray(ctLen + TAG_SIZE)
        if (ctLen > 0) {
            System.arraycopy(payload, NONCE_SIZE + TAG_SIZE, ctAndTag, 0, ctLen)
        }
        System.arraycopy(tag, 0, ctAndTag, ctLen, TAG_SIZE)

        return try {
            val cipher = Cipher.getInstance("AES/GCM/NoPadding")
            cipher.init(Cipher.DECRYPT_MODE, spec, GCMParameterSpec(TAG_SIZE * 8, nonce))
            cipher.doFinal(ctAndTag)
        } catch (_: Exception) {
            null
        }
    }

    companion object {
        private const val NONCE_SIZE = 12
        private const val TAG_SIZE = 16
    }
}

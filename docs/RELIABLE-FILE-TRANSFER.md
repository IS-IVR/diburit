# Reliable file transfer over phone audio

## Current implementation

The transfer path is now connected in code through these layers:

1. `FileTransferPacketizer` creates a versioned manifest and bounded data packets with sequence numbers and a SHA-256 digest for the original file.
2. `TransferFrameCodec` adds a protocol identifier, version, frame type, transfer ID, packet sequence, payload length, and CRC-32.
3. `PhoneAudio4FskModulator` converts each frame to mono 16-bit 8 kHz PCM using 4-FSK.
4. `PhoneAudioPcmTransport` sends PCM in bounded chunks and incrementally decodes captured PCM blocks into complete protocol frames.
5. `ReliableFileTransferSession` runs stop-and-wait delivery: it waits for an ACK for the manifest and every data packet, retries after a timeout, and accepts a final completion frame only when its SHA-256 matches.
6. The receiving side reassembles packets in sequence order, tolerates out-of-order delivery and identical duplicates, verifies the final hash, saves to a temporary sibling file, then atomically moves it to the destination without overwriting an existing file.
7. `PhoneAudioFileTransferController` connects the PCM transport to the reliable session, pumps incoming frames, exposes saved-file receipts, and cancels active sends when stopped.

## Safety and resource limits

- Default transfer packet payload: 256 bytes; configurable up to 1,024 bytes.
- Default maximum received file size: 64 MiB.
- Audio capture and playback queues are bounded.
- Incoming file names are reduced to safe base names; path traversal and unsupported characters are rejected.
- Existing destination files are not overwritten; a taken name is saved as `name (2).ext`.
- A corrupt or unexpected frame is skipped without ending reception.
- A received file is saved only after its full SHA-256 digest is verified.
- Stop/cancel propagates to an in-flight sender so it does not wait indefinitely for a missing ACK.

## Performance warning

The experimental 4-FSK profile uses 50 symbols per second and two bits per symbol (100 raw bit/s before framing). This is a conservative voice-band test profile, not a practical high-speed file-transfer rate. With the default 256-byte packet size, a data frame takes roughly tens of seconds to transmit, followed by an ACK in the reverse direction. Large files may take a very long time. Packet size, compression, FEC, symbol rate, and modulation need empirical tuning on a real call before making performance claims.

## Not yet validated

- The code does not install or bundle a virtual audio driver.
- The app does not automatically select or route the virtual microphone into the Windows Bluetooth HFP call uplink.
- WASAPI loopback from the selected local render endpoint has not been validated against a real phone call on physical Windows hardware.
- Echo cancellation, voice-activity detection, codec companding, packet loss, and clock drift can damage FSK frames on a cellular voice channel.
- ACK/retry and file persistence are tested with an in-memory duplex transport, not with a real telephone call.
- The WPF file-transfer controls remain disabled until the end-to-end HFP route is demonstrated on actual devices.

## Testing

The automated duplex test drops the first data frame, verifies that the sender retransmits it, then checks that the receiver saves the reconstructed file and that the stored bytes and SHA-256 match the original. A second test completes two consecutive transfers through the same receiver session.

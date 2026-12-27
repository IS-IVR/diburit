# Real-time PCM modem transport

## Scope

The 4-FSK demodulator now supports incremental PCM input. The decoder accepts arbitrary sample-block boundaries, scans preamble candidates once, reads a short frame header to determine the final waveform length, and validates complete frames with the existing transfer-frame CRC decoder. It does not require a complete call recording or a single large PCM array.

## Windows transport

`PhoneAudioPcmTransport` connects the stream decoder to `WasapiPcmBridge`:

- Captured 8 kHz mono 16-bit PCM loopback blocks are converted to samples and fed into the incremental decoder.
- Complete protocol frames are exposed through a bounded `ChannelReader<TransferFrame>`.
- Outbound frames are modulated and written to the selected virtual render endpoint in 4 KB PCM chunks.
- `SendTransferAsync` transmits a prepared transfer sequentially. It does not wait for ACKs or retry automatically yet.
- The transport does not install a virtual audio driver, change Windows default devices, create an HFP call, or prove that the selected virtual microphone is used by the phone-call application.

## Limits and next work

This is a live PCM transport layer, not yet a usable call-transfer workflow. The application does not yet start it from the transfer UI, apply manifest/data ACKs to the send queue, retry timed-out frames, or persist a completed incoming file. A loopback capture test and a real HFP phone-call test are still required on Windows.

The decoder bounds memory to one maximum protocol waveform plus a preamble tail. Default file packetization is 256 bytes, which produces much shorter audio frames than the protocol's absolute maximum payload.

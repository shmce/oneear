import AVFoundation
import CoreAudio
import Foundation

struct AudioCaptureError: LocalizedError {
    let step: String
    let status: OSStatus

    var errorDescription: String? {
        "\(step) failed (code \(status))"
    }
}

/// Captures everything the Mac plays, using the system audio tap built into macOS.
/// The Mac's own speakers are silent while the capture runs.
final class SystemAudioCapture {
    private let captureQueue = DispatchQueue(label: "OneEar.capture", qos: .userInteractive)
    private var tapID = AudioObjectID(kAudioObjectUnknown)
    private var deviceID = AudioObjectID(kAudioObjectUnknown)
    private var callbackID: AudioDeviceIOProcID?

    private(set) var isRunning = false

    /// Calls onSamples with 48 kHz stereo 16-bit sound on a background queue.
    func start(onSamples: @escaping (Data) -> Void) throws {
        do {
            try startCapture(onSamples: onSamples)
            isRunning = true
        } catch {
            stop()
            throw error
        }
    }

    func stop() {
        if let callbackID {
            AudioDeviceStop(deviceID, callbackID)
            AudioDeviceDestroyIOProcID(deviceID, callbackID)
        }

        if deviceID != kAudioObjectUnknown {
            AudioHardwareDestroyAggregateDevice(deviceID)
        }

        if tapID != kAudioObjectUnknown {
            AudioHardwareDestroyProcessTap(tapID)
        }

        callbackID = nil
        deviceID = AudioObjectID(kAudioObjectUnknown)
        tapID = AudioObjectID(kAudioObjectUnknown)
        isRunning = false
    }

    private func startCapture(onSamples: @escaping (Data) -> Void) throws {
        let tapDescription = CATapDescription(stereoGlobalTapButExcludeProcesses: [])
        tapDescription.uuid = UUID()
        tapDescription.name = "OneEar"
        tapDescription.isPrivate = true
        tapDescription.muteBehavior = .mutedWhenTapped
        try check(AudioHardwareCreateProcessTap(tapDescription, &tapID), "Capturing the Mac's sound")

        let tapFormat = try readProperty(tapID, kAudioTapPropertyFormat, initialValue: AudioStreamBasicDescription())
        let converter = try SampleConverter(tapFormat: tapFormat)

        let deviceDescription = try makeDeviceDescription(tapUID: tapDescription.uuid.uuidString)
        try check(AudioHardwareCreateAggregateDevice(deviceDescription as CFDictionary, &deviceID), "Preparing the capture device")

        let status = AudioDeviceCreateIOProcIDWithBlock(&callbackID, deviceID, captureQueue) { _, inputBuffers, _, _, _ in
            if let samples = converter.convert(inputBuffers) {
                onSamples(samples)
            }
        }
        try check(status, "Connecting to the capture device")
        try check(AudioDeviceStart(deviceID, callbackID), "Starting the capture device")
    }

    /// A tap can only be read through a private virtual device that combines it with the real output device.
    private func makeDeviceDescription(tapUID: String) throws -> [String: Any] {
        let outputDeviceID = try readProperty(
            AudioObjectID(kAudioObjectSystemObject),
            kAudioHardwarePropertyDefaultOutputDevice,
            initialValue: AudioObjectID(kAudioObjectUnknown)
        )
        let outputUIDReference = try readProperty(
            outputDeviceID,
            kAudioDevicePropertyDeviceUID,
            initialValue: Unmanaged<CFString>?.none
        )

        guard let outputUID = outputUIDReference?.takeRetainedValue() as String? else {
            throw AudioCaptureError(step: "Finding the Mac's output device", status: kAudioHardwareBadDeviceError)
        }

        return [
            kAudioAggregateDeviceNameKey: "OneEar Capture",
            kAudioAggregateDeviceUIDKey: UUID().uuidString,
            kAudioAggregateDeviceMainSubDeviceKey: outputUID,
            kAudioAggregateDeviceIsPrivateKey: true,
            kAudioAggregateDeviceIsStackedKey: false,
            kAudioAggregateDeviceTapAutoStartKey: true,
            kAudioAggregateDeviceSubDeviceListKey: [
                [kAudioSubDeviceUIDKey: outputUID]
            ],
            kAudioAggregateDeviceTapListKey: [
                [kAudioSubTapUIDKey: tapUID, kAudioSubTapDriftCompensationKey: true] as [String: Any]
            ]
        ]
    }

    private func readProperty<Value>(
        _ objectID: AudioObjectID,
        _ selector: AudioObjectPropertySelector,
        initialValue: Value
    ) throws -> Value {
        var address = AudioObjectPropertyAddress(
            mSelector: selector,
            mScope: kAudioObjectPropertyScopeGlobal,
            mElement: kAudioObjectPropertyElementMain
        )
        var size = UInt32(MemoryLayout<Value>.size)
        var value = initialValue
        let status = withUnsafeMutablePointer(to: &value) { pointer in
            AudioObjectGetPropertyData(objectID, &address, 0, nil, &size, pointer)
        }
        try check(status, "Reading the Mac's sound settings")
        return value
    }

    private func check(_ status: OSStatus, _ step: String) throws {
        guard status == noErr else {
            throw AudioCaptureError(step: step, status: status)
        }
    }
}

/// Converts captured sound to the 48 kHz stereo 16-bit format that the PC expects.
private final class SampleConverter {
    private let inputFormat: AVAudioFormat
    private let outputFormat: AVAudioFormat
    private let converter: AVAudioConverter

    init(tapFormat: AudioStreamBasicDescription) throws {
        var description = tapFormat

        guard
            let inputFormat = AVAudioFormat(streamDescription: &description),
            inputFormat.isInterleaved,
            let outputFormat = AVAudioFormat(
                commonFormat: .pcmFormatInt16,
                sampleRate: WireProtocol.sampleRate,
                channels: 2,
                interleaved: true
            ),
            let converter = AVAudioConverter(from: inputFormat, to: outputFormat)
        else {
            throw AudioCaptureError(step: "Reading the captured sound format", status: kAudioDeviceUnsupportedFormatError)
        }

        self.inputFormat = inputFormat
        self.outputFormat = outputFormat
        self.converter = converter
    }

    func convert(_ inputBuffers: UnsafePointer<AudioBufferList>) -> Data? {
        // The tap comes after any inputs that belong to the output device, such as a headset microphone.
        let buffers = UnsafeMutableAudioBufferListPointer(UnsafeMutablePointer(mutating: inputBuffers))

        guard let tapBuffer = buffers.last, tapBuffer.mDataByteSize > 0 else {
            return nil
        }

        var tapBufferList = AudioBufferList(mNumberBuffers: 1, mBuffers: tapBuffer)
        return withUnsafePointer(to: &tapBufferList) { pointer in
            guard let input = AVAudioPCMBuffer(pcmFormat: inputFormat, bufferListNoCopy: pointer, deallocator: nil) else {
                return nil
            }

            input.frameLength = tapBuffer.mDataByteSize / inputFormat.streamDescription.pointee.mBytesPerFrame
            return convert(input)
        }
    }

    private func convert(_ input: AVAudioPCMBuffer) -> Data? {
        let rateRatio = outputFormat.sampleRate / inputFormat.sampleRate
        let capacity = AVAudioFrameCount(Double(input.frameLength) * rateRatio) + 64

        guard let output = AVAudioPCMBuffer(pcmFormat: outputFormat, frameCapacity: capacity) else {
            return nil
        }

        var wasInputSupplied = false
        var conversionError: NSError?
        converter.convert(to: output, error: &conversionError) { _, inputStatus in
            if wasInputSupplied {
                inputStatus.pointee = .noDataNow
                return nil
            }

            wasInputSupplied = true
            inputStatus.pointee = .haveData
            return input
        }

        guard conversionError == nil, output.frameLength > 0, let samples = output.int16ChannelData else {
            return nil
        }

        let byteCount = Int(output.frameLength) * Int(outputFormat.streamDescription.pointee.mBytesPerFrame)
        return Data(bytes: samples[0], count: byteCount)
    }
}

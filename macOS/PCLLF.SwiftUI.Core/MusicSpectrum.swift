// SPDX-License-Identifier: MPL-2.0
import Accelerate
import AVFoundation
import Foundation

// The AVAudioPlayerNode tap is only the selected local file. Never request
// microphone or system audio. A busy reader simply drops one tap buffer.
final class MusicSamples:@unchecked Sendable {
    static let capacity = 8192
    private let gate = NSLock()
    private var enabled = false
    private var ring = [Float](repeating:0,count:capacity)
    private var position = 0
    private var rate = 0.0
    private var revision:UInt64 = 0

    func setEnabled(_ value:Bool,reset:Bool = false) {
        gate.lock()
        defer {gate.unlock()}
        guard reset || enabled != value else {return}
        enabled = value
        position = 0
        rate = 0
        ring.withUnsafeMutableBufferPointer{$0.update(repeating:0)}
        revision &+= 1
    }
    func accept(_ buffer:AVAudioPCMBuffer) {
        guard let data = buffer.floatChannelData,!buffer.format.isInterleaved else {return}
        append(data[0],other:buffer.format.channelCount>1 ? data[1]:nil,
               count:Int(buffer.frameLength),sampleRate:buffer.format.sampleRate)
    }
    func append(_ channel:UnsafePointer<Float>,other:UnsafePointer<Float>? = nil,count:Int,sampleRate:Double) {
        guard count>0,sampleRate.isFinite,sampleRate>0,gate.try() else {return}
        defer {gate.unlock()}
        guard enabled else {return}
        rate = sampleRate
        for index in max(0,count-Self.capacity)..<count {
            let value = other.map{(channel[index]+$0[index])*0.5} ?? channel[index]
            ring[position] = value.isFinite ? max(-1,min(1,value)):0
            position = (position+1) & (Self.capacity-1)
        }
        revision &+= 1
    }
    func snapshot(into output:inout [Float],since previous:inout UInt64)->Double? {
        guard output.count == Self.capacity else {return nil}
        gate.lock()
        defer {gate.unlock()}
        guard enabled,rate>0,revision != previous else {return nil}
        let head = position
        ring.withUnsafeBufferPointer {source in
            output.withUnsafeMutableBufferPointer {target in
                target.baseAddress!.update(from:source.baseAddress!+head,count:Self.capacity-head)
                if head>0 {target.baseAddress!.advanced(by:Self.capacity-head).update(from:source.baseAddress!,count:head)}
            }
        }
        previous = revision
        return rate
    }
}

private final class MusicTransform {
    private let count:Int
    private let exponent:vDSP_Length
    private let setup:FFTSetup?
    private var window:[Float]
    private var input,real,imaginary,power:[Float]

    init(size:Int) {
        count = size
        exponent = vDSP_Length(size.trailingZeroBitCount)
        setup = vDSP_create_fftsetup(exponent,FFTRadix(kFFTRadix2))
        window = .init(repeating:0,count:size)
        input = window
        real = .init(repeating:0,count:size/2)
        imaginary = real
        power = real
        vDSP_hann_window(&window,vDSP_Length(size),Int32(vDSP_HANN_DENORM))
    }
    deinit {if let setup {vDSP_destroy_fftsetup(setup)}}

    func update(_ samples:[Float]) {
        guard let setup,samples.count>=count else {return}
        samples.withUnsafeBufferPointer {source in
            vDSP_vmul(source.baseAddress!.advanced(by:samples.count-count),1,window,1,&input,1,vDSP_Length(count))
        }
        real.withUnsafeMutableBufferPointer {r in
            imaginary.withUnsafeMutableBufferPointer {i in
                var split = DSPSplitComplex(realp:r.baseAddress!,imagp:i.baseAddress!)
                input.withUnsafeBytes {raw in
                    vDSP_ctoz(raw.bindMemory(to:DSPComplex.self).baseAddress!,2,&split,1,vDSP_Length(count/2))
                }
                vDSP_fft_zrip(setup,&split,1,exponent,FFTDirection(FFT_FORWARD))
                split.imagp[0] = 0
                vDSP_zvmags(&split,1,&power,1,vDSP_Length(count/2))
            }
        }
    }
    func level(low:Double,high:Double,rate:Double)->Double {
        let bins = Double(count)/rate
        let start = min(power.count-1,max(1,Int((low*bins).rounded())))
        let end = min(power.count-1,max(start,Int((high*bins).rounded())))
        let peak = Double(power[start...end].max() ?? 0)
        let db = 10*log10(max(1e-12,peak*4/Double(count*count)))
        return max(0,min(1,(db+60)/44))
    }
}

// Same two time windows and bass crossover as the modern visualizer. Analysis
// is demand-driven by the visible canvas, independent of the audio render thread.
final class MusicSpectrum {
    private let short = MusicTransform(size:2048)
    private let long = MusicTransform(size:8192)
    private var samples = [Float](repeating:0,count:MusicSamples.capacity)
    private var revision:UInt64 = 0
    private var longDue = true
    private var levels:[Double] = []
    private var targets:[Double] = []
    private var last:TimeInterval?
    private var lastInput:TimeInterval = 0

    func frame(source:MusicSamples,count requested:Int,now:TimeInterval)->[Double] {
        let count = max(1,min(200,requested))
        if levels.count != count {
            levels = .init(repeating:0,count:count)
            targets = levels
            revision = 0
            longDue = true
        }
        let dt = min(0.12,max(0.001,now-(last ?? now-1/30)))
        last = now
        if let rate = source.snapshot(into:&samples,since:&revision) {
            short.update(samples)
            if longDue {long.update(samples)}
            longDue.toggle()
            lastInput = now
            let upper = min(16_000,rate*0.48)
            let factor = pow(upper/40,1/Double(count))
            var low = 40.0
            for i in targets.indices {
                let high = low * factor
                let blend = max(0,min(1,(sqrt(low*high)-180)/180))
                let bass = blend == 1 ? 0:long.level(low:low,high:high,rate:rate)
                let fast = blend == 0 ? 0:short.level(low:low,high:high,rate:rate)
                targets[i] = bass*(1-blend)+fast*blend
                low = high
            }
        } else if now-lastInput>0.25 {
            for i in targets.indices {targets[i] = 0}
        }
        for i in levels.indices {
            let time = targets[i] > levels[i] ? 0.055:0.22
            levels[i] += (targets[i]-levels[i])*(1-exp(-dt/time))
        }
        return levels
    }
}

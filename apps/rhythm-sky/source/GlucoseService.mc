import Toybox.Application;
import Toybox.Background;
import Toybox.Lang;
import Toybox.System;
import Toybox.Time;

(:background)
class GlucoseService extends System.ServiceDelegate {
    private var _generation;
    function initialize() { ServiceDelegate.initialize(); }

    function onTemporalEvent() as Void {
        if (!RhythmRelay.configured() || Application.Properties.getValue("glucose") == false) {
            Background.exit(null);
            return;
        }
        _generation = Application.Storage.getValue("relayGeneration");
        try { RhythmRelay.fetchPath("glucose", method(:received)); }
        catch (e) { received(-1, null); }
    }

    function received(code as Number, data as Dictionary or String or Null) as Void {
        if (Application.Storage.getValue("relayGeneration") == _generation) {
            var record = Application.Storage.getValue("rhythmGlucose");
            var next = receivedGlucose(record instanceof Dictionary ? record : null, code, data, Time.now().value());
            Application.Storage.setValue("rhythmGlucose", next);
        }
        Background.exit(true);
    }
}

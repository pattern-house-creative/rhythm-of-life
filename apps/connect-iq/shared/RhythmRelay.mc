import Toybox.Application;
import Toybox.Communications;
import Toybox.Lang;

// Garmin Connect relays this HTTPS request. Send only a watch-specific key, in a header.
(:background)
module RhythmRelay {
    function configured() as Boolean {
        var host = Application.Properties.getValue("rhythmHost");
        var key = Application.Properties.getValue("rhythmKey");
        return host instanceof String && validHost(host) &&
            key instanceof String && key.length() == 43;
    }

    function validHost(host as String) as Boolean {
        if (host.length() == 0 || host.length() > 253) { return false; }
        var separator = host.find(":");
        if (separator != null) {
            if (separator == 0 || separator == host.length() - 1) { return false; }
            var port = host.substring(separator + 1, host.length());
            if (port.length() > 5) { return false; }
            var digits = port.toCharArray();
            for (var n = 0; n < digits.size(); n++) {
                if ("0123456789".find(digits[n].toString()) == null) { return false; }
            }
            if (port.toNumber() < 1 || port.toNumber() > 65535) { return false; }
            host = host.substring(0, separator);
        }
        var allowed = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.-";
        var chars = host.toCharArray();
        for (var i = 0; i < chars.size(); i++) {
            if (allowed.find(chars[i].toString()) == null) { return false; }
        }
        return true;
    }

    function fetchPath(path as String, callback as Method) as Void {
        var host = Application.Properties.getValue("rhythmHost") as String;
        var key = Application.Properties.getValue("rhythmKey") as String;
        Communications.makeWebRequest("https://" + host + "/api/watch/" + path, null, {
            :method => Communications.HTTP_REQUEST_METHOD_GET,
            :headers => {"Authorization" => "Bearer " + key},
            :responseType => Communications.HTTP_RESPONSE_CONTENT_TYPE_JSON
        }, callback);
    }
}

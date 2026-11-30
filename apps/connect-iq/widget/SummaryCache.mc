import Toybox.Lang;

(:glance, :background)
module SummaryCache {
    function receive(old as Dictionary?, code as Number, data, now as Number) as Dictionary {
        if (code == 200 && data instanceof Dictionary && data["title"] instanceof String &&
            data["detail"] instanceof String && data["checked"] instanceof Number &&
            data["expires"] instanceof Number && data["asOf"] instanceof Number &&
            data["expires"] > now && data["checked"] <= now + 60 && data["asOf"] <= now + 60) {
            if (old != null && old["checked"] instanceof Number && old["checked"] > data["checked"]) { return old; }
            return data;
        }
        if (code == 401 || code == 403) { return {"setup"=>true}; }
        if (old != null && code != 200) {
            old["offline"] = true;
            return old;
        }
        return {"offline"=>true};
    }
    function usable(data as Dictionary?, now as Number) as Boolean {
        return data != null && data["expires"] instanceof Number && data["checked"] instanceof Number &&
            data["asOf"] instanceof Number && data["checked"] <= now+60 && data["expires"] > now &&
            data["title"] instanceof String && data["detail"] instanceof String;
    }
}

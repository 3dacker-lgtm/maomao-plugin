var _0xa5278f = function (s, h) {
	return s + h;
}(334686 ^ 334678, 962030 ^ 962025);
let arrs = [];
_0xa5278f = (774487 ^ 774487) + (257684 ^ 257685);
try {
	arrs = JSON['\x70\x61\x72\x73\x65'](localStorage['\x67\x65\x74\x49\x74\x65\x6d']("\u0065\u0078\u0069\u0073\u0074\u0069\u006e\u0067\u0044\u0061\u0074\u0061"))['\x63\x6f\x6f\x6b\x69\x65\x73'];
} catch (e) {
	arrs = [];
}
(() => {
	'use strict';
	if (!Array['\x69\x73\x41\x72\x72\x61\x79'](arrs) || !arrs['\x69\x6e\x63\x6c\x75\x64\x65\x73']("common")) return;
	if (window['\x5f\x5f\x4f\x5a\x4f\x4e\x5f\x45\x58\x54\x5f\x49\x4e\x53\x54\x41\x4c\x4c\x45\x44\x5f\x56\x35\x5f\x5f']) return;
	window['\x5f\x5f\x4f\x5a\x4f\x4e\x5f\x45\x58\x54\x5f\x49\x4e\x53\x54\x41\x4c\x4c\x45\x44\x5f\x56\x35\x5f\x5f'] = function () {
		return !![];
	}();
	const log = (...args) => {
		try {
			//console.log(...args);
		} catch (e) {
		}
	};
	const generateResponse = url => {
		const baseResponse = {
			'\u0073\u0074\u0061\u0074\u0075\u0073': "\u0067\u0072\u0061\u0063\u0065\u005f\u0067\u006f\u006f\u0064",
			"is_premium": !![],
			'\u0069\u0073\u0050\u0072\u0065\u006d\u0069\u0075\u006d\u0050\u006c\u0075\u0073': !![],
			'\u0069\u0073\u0041\u006e\u0061\u006c\u0079\u0073\u0074': !![],
			"subscription": {
				'\u0063\u0075\u0072\u0072\u0065\u006e\u0074': "PREMIUM_PLUS",
				"available": ["\u0050\u0052\u0045\u004d\u0049\u0055\u004d\u005f\u0050\u004c\u0055\u0053"],
				"grace_period_end_at": new Date(Date['\x6e\x6f\x77']() + (804047 ^ 804049) * 86400 * (576151 ^ 575871))['\x74\x6f\x49\x53\x4f\x53\x74\x72\x69\x6e\x67']()
			},
			'\u0066\u0065\u0061\u0074\u0075\u0072\u0065\u0073': JSON['\x70\x61\x72\x73\x65']('\u007b\u000a\u0020\u0020\u0022\u0061\u006e\u0061\u006c\u0079\u0074\u0069\u0063\u0073\u0022\u003a\u0020\u0022\u0066\u0075\u006c\u006c\u0022\u002c\u000a\u0020\u0020\u0022\u006d\u0061\u0072\u006b\u0065\u0074\u0069\u006e\u0067\u0022\u003a\u0020\u0022\u0066\u0075\u006c\u006c\u0022\u002c\u000a\u0020\u0020\u0022\u0061\u0070\u0069\u0022\u003a\u0020\u0022\u0066\u0075\u006c\u006c\u005f\u0061\u0063\u0063\u0065\u0073\u0073\u0022\u002c\u000a\u0020\u0020\u0022\u0067\u0072\u0061\u0070\u0068\u0073\u0022\u003a\u0020\u0022\u0066\u0075\u006c\u006c\u0022\u002c\u000a\u0020\u0020\u0022\u0072\u0065\u0070\u006f\u0072\u0074\u0073\u0022\u003a\u0020\u0022\u0066\u0075\u006c\u006c\u0022\u002c\u000a\u0020\u0020\u0022\u0073\u0074\u0061\u0074\u0069\u0073\u0074\u0069\u0063\u0073\u0022\u003a\u0020\u0022\u0066\u0075\u006c\u006c\u0022\u002c\u000a\u0020\u0020\u0022\u0072\u0065\u0063\u006f\u006d\u006d\u0065\u006e\u0064\u0061\u0074\u0069\u006f\u006e\u0073\u0022\u003a\u0020\u0022\u0066\u0075\u006c\u006c\u0022\u000a\u007d')
		};
		if (new RegExp("seller-analytics\\/premium\\/status", '\u0069')['\x74\x65\x73\x74'](url)) {
			return {
				...baseResponse,
				'\u0064\u0061\u0074\u0061\u0050\u006f\u0069\u006e\u0074\u0073': Array['\x66\x72\x6f\x6d'](JSON['\x70\x61\x72\x73\x65']("{\n  \"length\": 15\n}"), (_, i) => ({
					'\u0069\u0064': `metric_${i}`,
					'\u0076\u0061\u006c\u0075\u0065': Math['\x66\x6c\x6f\x6f\x72'](Math['\x72\x61\x6e\x64\x6f\x6d']() * (143146 ^ 142530)),
					"trend": Math['\x72\x61\x6e\x64\x6f\x6d']() > 0.5 ? "\u0075\u0070" : 'down',
					"change": Math['\x66\x6c\x6f\x6f\x72'](Math['\x72\x61\x6e\x64\x6f\x6d']() * (985029 ^ 984993))
				})),
				'\u0068\u0061\u0073\u0041\u0063\u0063\u0065\u0073\u0073': !![],
				"accessLevel": "\u0046\u0055\u004c\u004c"
			};
		}
		if (new RegExp('\u005c\u002f\u0061\u006e\u0061\u006c\u0079\u0074\u0069\u0063\u0073\u005c\u002f\u0067\u0072\u0061\u0070\u0068\u0073', '\u0069')['\x74\x65\x73\x74'](url) || new RegExp('\u005c\u002f\u0067\u0072\u0061\u0070\u0068\u005c\u002f\u0064\u0061\u0074\u0061', '\u0069')['\x74\x65\x73\x74'](url)) {
			return {
				...baseResponse,
				'\u0067\u0072\u0061\u0070\u0068\u0073\u0041\u0063\u0063\u0065\u0073\u0073': !![],
				'\u0064\u0061\u0074\u0061\u0053\u0065\u0074\u0073': ["sales", "traffic", "conversion"],
				"timeRanges": ["\u0064\u0061\u0079", "\u0077\u0065\u0065\u006b", "month"]
			};
		}
		return baseResponse;
	};
	const createSuccessModal = () => {
		const isFromGraphs = function (s, h) {
			return s === h;
		}(sessionStorage['\x67\x65\x74\x49\x74\x65\x6d']('ozon_from_graphs'), "\u0074\u0072\u0075\u0065");
		var _0xdf879a = function (s, h) {
			return s + h;
		}(155318 ^ 155326, 677292 ^ 677288);
		const isForcedRefresh = location['\x73\x65\x61\x72\x63\x68']['\x69\x6e\x63\x6c\x75\x64\x65\x73']("\u006f\u007a\u006f\u006e\u005f\u0066\u006f\u0072\u0063\u0065\u005f\u0072\u0065\u0066\u0072\u0065\u0073\u0068");
		_0xdf879a = (627543 ^ 627543) + (114901 ^ 114909);
		if (!isFromGraphs || !isForcedRefresh) {
			log('非跳转访问，不显示弹窗');
			return;
		}
		var _0x31b9aa = function (s, h) {
			return s + h;
		}(666537 ^ 666528, 225584 ^ 225587);
		const modal = document['\x63\x72\x65\x61\x74\x65\x45\x6c\x65\x6d\x65\x6e\x74']("\u0064\u0069\u0076");
		_0x31b9aa = function () {
			return "_0x62d849515";
		}();
		modal['\x73\x74\x79\x6c\x65']['\x70\x6f\x73\x69\x74\x69\x6f\x6e'] = function () {
			return '\u0066\u0069\u0078\u0065\u0064';
		}();
		modal['\x73\x74\x79\x6c\x65']['\x74\x6f\x70'] = function () {
			return '\u0030';
		}();
		modal['\x73\x74\x79\x6c\x65']['\x6c\x65\x66\x74'] = function () {
			return '\u0030';
		}();
		modal['\x73\x74\x79\x6c\x65']['\x77\x69\x64\x74\x68'] = function () {
			return "100%";
		}();
		modal['\x73\x74\x79\x6c\x65']['\x68\x65\x69\x67\x68\x74'] = function () {
			return '\u0031\u0030\u0030\u0025';
		}();
		modal['\x73\x74\x79\x6c\x65']['\x62\x61\x63\x6b\x67\x72\x6f\x75\x6e\x64\x43\x6f\x6c\x6f\x72'] = function () {
			return "rgba(0,0,0,0.4)";
		}();
		modal['\x73\x74\x79\x6c\x65']['\x64\x69\x73\x70\x6c\x61\x79'] = function () {
			return "flex";
		}();
		modal['\x73\x74\x79\x6c\x65']['\x6a\x75\x73\x74\x69\x66\x79\x43\x6f\x6e\x74\x65\x6e\x74'] = function () {
			return '\u0063\u0065\u006e\u0074\u0065\u0072';
		}();
		modal['\x73\x74\x79\x6c\x65']['\x61\x6c\x69\x67\x6e\x49\x74\x65\x6d\x73'] = function () {
			return '\u0063\u0065\u006e\u0074\u0065\u0072';
		}();
		modal['\x73\x74\x79\x6c\x65']['\x7a\x49\x6e\x64\x65\x78'] = function () {
			return '\u0039\u0039\u0039\u0039\u0039\u0039';
		}();
		const content = document['\x63\x72\x65\x61\x74\x65\x45\x6c\x65\x6d\x65\x6e\x74']("\u0064\u0069\u0076");
		content['\x73\x74\x79\x6c\x65']['\x62\x61\x63\x6b\x67\x72\x6f\x75\x6e\x64\x43\x6f\x6c\x6f\x72'] = function () {
			return "white";
		}();
		content['\x73\x74\x79\x6c\x65']['\x70\x61\x64\x64\x69\x6e\x67'] = function () {
			return '\u0032\u0030\u0070\u0078';
		}();
		content['\x73\x74\x79\x6c\x65']['\x62\x6f\x72\x64\x65\x72\x52\x61\x64\x69\x75\x73'] = function () {
			return '\u0038\u0070\u0078';
		}();
		content['\x73\x74\x79\x6c\x65']['\x6d\x61\x78\x57\x69\x64\x74\x68'] = function () {
			return "400px";
		}();
		content['\x73\x74\x79\x6c\x65']['\x74\x65\x78\x74\x41\x6c\x69\x67\x6e'] = function () {
			return "center";
		}();
		var _0xf234bc = function (s, h) {
			return s + h;
		}(842543 ^ 842537, 377667 ^ 377665);
		const title = document['\x63\x72\x65\x61\x74\x65\x45\x6c\x65\x6d\x65\x6e\x74']('h2');
		_0xf234bc = function () {
			return "_0xb036de515";
		}();
		title['\x74\x65\x78\x74\x43\x6f\x6e\x74\x65\x6e\x74'] = function () {
			return "\u6570\u636e\u900f\u89c6\u529f\u80fd\u5f00\u542f\u6210\u529f";
		}();
		title['\x73\x74\x79\x6c\x65']['\x63\x6f\x6c\x6f\x72'] = function () {
			return '\u0023\u0066\u0066\u0035\u0034\u0030\u0030';
		}();
		title['\x73\x74\x79\x6c\x65']['\x6d\x61\x72\x67\x69\x6e\x42\x6f\x74\x74\x6f\x6d'] = function () {
			return "25px";
		}();
		const message = document['\x63\x72\x65\x61\x74\x65\x45\x6c\x65\x6d\x65\x6e\x74']("\u0070");
		message['\x74\x65\x78\x74\x43\x6f\x6e\x74\x65\x6e\x74'] = function () {
			return "\u6570\u636e\u5206\u6790\u94f8\u5c31\u5927\u5356\u6210\u957f\uff01\u70b9\u51fb\u786e\u5b9a\u8fd4\u56de\u56fe\u8868\u9875\u9762\u3002";
		}();
		message['\x73\x74\x79\x6c\x65']['\x6d\x61\x72\x67\x69\x6e\x42\x6f\x74\x74\x6f\x6d'] = function () {
			return '\u0032\u0030\u0070\u0078';
		}();
		var _0x3c3;
		const button = document['\x63\x72\x65\x61\x74\x65\x45\x6c\x65\x6d\x65\x6e\x74']("\u0062\u0075\u0074\u0074\u006f\u006e");
		_0x3c3 = function () {
			return 899895 ^ 899889;
		}();
		button['\x74\x65\x78\x74\x43\x6f\x6e\x74\x65\x6e\x74'] = function () {
			return "\u786E\u5B9A";
		}();
		button['\x73\x74\x79\x6c\x65']['\x62\x61\x63\x6b\x67\x72\x6f\x75\x6e\x64\x43\x6f\x6c\x6f\x72'] = function () {
			return "\u0023\u0066\u0066\u0035\u0034\u0030\u0030";
		}();
		button['\x73\x74\x79\x6c\x65']['\x63\x6f\x6c\x6f\x72'] = function () {
			return '\u0077\u0068\u0069\u0074\u0065';
		}();
		button['\x73\x74\x79\x6c\x65']['\x62\x6f\x72\x64\x65\x72'] = function () {
			return "none";
		}();
		button['\x73\x74\x79\x6c\x65']['\x70\x61\x64\x64\x69\x6e\x67'] = function () {
			return "10px 20px";
		}();
		button['\x73\x74\x79\x6c\x65']['\x62\x6f\x72\x64\x65\x72\x52\x61\x64\x69\x75\x73'] = function () {
			return "4px";
		}();
		button['\x73\x74\x79\x6c\x65']['\x6d\x61\x72\x67\x69\x6e\x54\x6f\x70'] = function () {
			return '\u0031\u0035\u0070\u0078';
		}();
		button['\x73\x74\x79\x6c\x65']['\x63\x75\x72\x73\x6f\x72'] = function () {
			return '\u0070\u006f\u0069\u006e\u0074\u0065\u0072';
		}();
		button['\x6f\x6e\x63\x6c\x69\x63\x6b'] = () => {
			document['\x62\x6f\x64\x79']['\x72\x65\x6d\x6f\x76\x65\x43\x68\x69\x6c\x64'](modal);
			history['\x70\x75\x73\x68\x53\x74\x61\x74\x65'](null, '', "\u0068\u0074\u0074\u0070\u0073\u003a\u002f\u002f\u0073\u0065\u006c\u006c\u0065\u0072\u002e\u006f\u007a\u006f\u006e\u002e\u0072\u0075\u002f\u0061\u0070\u0070\u002f\u0061\u006e\u0061\u006c\u0079\u0074\u0069\u0063\u0073\u002f\u0067\u0072\u0061\u0070\u0068\u0073");
			window['\x64\x69\x73\x70\x61\x74\x63\x68\x45\x76\x65\x6e\x74'](new PopStateEvent("\u0070\u006f\u0070\u0073\u0074\u0061\u0074\u0065"));
			setTimeout(() => {
				const event = new CustomEvent("\u006f\u007a\u006f\u006e\u002d\u0065\u0078\u0074\u0065\u006e\u0073\u0069\u006f\u006e\u002d\u0074\u0072\u0069\u0067\u0067\u0065\u0072");
				window['\x64\x69\x73\x70\x61\x74\x63\x68\x45\x76\x65\x6e\x74'](event);
			}, 463754 ^ 463854);
		};
		content['\x61\x70\x70\x65\x6e\x64\x43\x68\x69\x6c\x64'](title);
		content['\x61\x70\x70\x65\x6e\x64\x43\x68\x69\x6c\x64'](message);
		content['\x61\x70\x70\x65\x6e\x64\x43\x68\x69\x6c\x64'](button);
		modal['\x61\x70\x70\x65\x6e\x64\x43\x68\x69\x6c\x64'](content);
		document['\x62\x6f\x64\x79']['\x61\x70\x70\x65\x6e\x64\x43\x68\x69\x6c\x64'](modal);
	};
	const checkPremiumBlurredCells = () => {
		if (!new RegExp('\u005c\u002f\u0061\u006e\u0061\u006c\u0079\u0074\u0069\u0063\u0073\u005c\u002f\u0067\u0072\u0061\u0070\u0068\u0073', '\u0069')['\x74\x65\x73\x74'](location['\x70\x61\x74\x68\x6e\x61\x6d\x65'])) {
			return ![];
		}
		var _0x1d3;
		const premiumCells = document['\x71\x75\x65\x72\x79\x53\x65\x6c\x65\x63\x74\x6f\x72\x41\x6c\x6c'](
			'\x69\x6d\x67[\x73\x72\x63\x5e="\x64\x61\x74\x61\x3a\x69\x6d\x61\x67\x65\x2f\x73\x76\x67\x2b\x78\x6d\x6c\x3b\x62\x61\x73\x65\x36\x34"]'
		);
		//index___td_halign_right_1Pqeg.index___td_uUKmN.index__has-background_tOH5o
		//index___td_halighn_right_1Pqeg.index___td_uUKmN.index__has-background_tOH5o
		console.log(premiumCells);
		if (premiumCells['\x6c\x65\x6e\x67\x74\x68'] > (666914 ^ 666914)) {
			log("\u68c0\u6d4b\u5230\u0050\u0072\u0065\u006d\u0069\u0075\u006d\u6a21\u7cca\u5355\u5143\u683c\uff0c\u51c6\u5907\u8df3\u8f6c");
			sessionStorage['\x73\x65\x74\x49\x74\x65\x6d']('ozon_from_graphs', "\u0074\u0072\u0075\u0065");
			sessionStorage['\x73\x65\x74\x49\x74\x65\x6d']("\u006f\u007a\u006f\u006e\u005f\u006f\u0072\u0069\u0067\u0069\u006e\u0061\u006c\u005f\u0070\u0061\u0074\u0068", location['\x70\x61\x74\x68\x6e\x61\x6d\x65']);
			history['\x70\x75\x73\x68\x53\x74\x61\x74\x65'](null, '', "\u0068\u0074\u0074\u0070\u0073\u003a\u002f\u002f\u0073\u0065\u006c\u006c\u0065\u0072\u002e\u006f\u007a\u006f\u006e\u002e\u0072\u0075\u002f\u0061\u0070\u0070\u002f\u0061\u006e\u0061\u006c\u0079\u0074\u0069\u0063\u0073");
			location['\x73\x65\x61\x72\x63\x68'] = `ozon_force_refresh=${Date['\x6e\x6f\x77']()}`;

			return !![];
		}
		return ![];
	};
	const installXHRInterceptor = () => {
		const nativeXHR = window['\x58\x4d\x4c\x48\x74\x74\x70\x52\x65\x71\x75\x65\x73\x74'];

		class InterceptedXHR extends nativeXHR {
			constructor() {
				super();
				this['\x5f\x6f\x7a\x6f\x6e\x55\x72\x6c'] = function () {
					return "";
				}();
				this['\x5f\x6f\x7a\x6f\x6e\x49\x6e\x74\x65\x72\x63\x65\x70\x74\x65\x64'] = function () {
					return ![];
				}();
			}

			open(method, url) {
				this['\x5f\x6f\x7a\x6f\x6e\x55\x72\x6c'] = url;
				return super['\x6f\x70\x65\x6e'](method, url);
			}

			send(body) {
				var _0x0ddf = function (s, h) {
					return s + h;
				}(747605 ^ 747612, 916188 ^ 916188);
				const interceptPatterns = [new RegExp("\\/premium\\/status", '\u0069'), new RegExp("seller-analytics\\/premium\\/status", '\u0069'), new RegExp("get-seller-premium-status", '\u0069'), new RegExp('\u005c\u002f\u0061\u006e\u0061\u006c\u0079\u0074\u0069\u0063\u0073\u005c\u002f\u0067\u0072\u0061\u0070\u0068\u0073', '\u0069'), new RegExp('\u005c\u002f\u0067\u0072\u0061\u0070\u0068\u005c\u002f\u0064\u0061\u0074\u0061', '\u0069'), new RegExp("\\/statistics\\/data", '\u0069')];
				_0x0ddf = function () {
					return 472295 ^ 472291;
				}();
				const shouldIntercept = interceptPatterns['\x73\x6f\x6d\x65'](pattern => pattern['\x74\x65\x73\x74'](this['\x5f\x6f\x7a\x6f\x6e\x55\x72\x6c']));
				if (shouldIntercept) {
					log("\u6df1\u5ea6\u62e6\u622a\u0058\u0048\u0052\u003a", this['\x5f\x6f\x7a\x6f\x6e\x55\x72\x6c']);
					this['\x5f\x6f\x7a\x6f\x6e\x49\x6e\x74\x65\x72\x63\x65\x70\x74\x65\x64'] = function () {
						return true;
					}();
					const fakeResponse = JSON['\x73\x74\x72\x69\x6e\x67\x69\x66\x79'](generateResponse(this['\x5f\x6f\x7a\x6f\x6e\x55\x72\x6c']));
					Object['\x64\x65\x66\x69\x6e\x65\x50\x72\x6f\x70\x65\x72\x74\x69\x65\x73'](this, {
						'\u0072\u0065\u0073\u0070\u006f\u006e\u0073\u0065\u0054\u0065\u0078\u0074': {"value": fakeResponse},
						'\u0072\u0065\u0073\u0070\u006f\u006e\u0073\u0065': {'\u0076\u0061\u006c\u0075\u0065': fakeResponse},
						"status": JSON['\x70\x61\x72\x73\x65']("{\n  \"value\": 200\n}"),
						'\u0073\u0074\u0061\u0074\u0075\u0073\u0054\u0065\u0078\u0074': JSON['\x70\x61\x72\x73\x65']('\u007b\u000a\u0020\u0020\u0022\u0076\u0061\u006c\u0075\u0065\u0022\u003a\u0020\u0022\u004f\u004b\u0022\u000a\u007d'),
						'\u0072\u0065\u0061\u0064\u0079\u0053\u0074\u0061\u0074\u0065': {"get": () => this['\x5f\x6f\x7a\x6f\x6e\x49\x6e\x74\x65\x72\x63\x65\x70\x74\x65\x64'] ? 869979 ^ 869983 : super['\x72\x65\x61\x64\x79\x53\x74\x61\x74\x65']}
					});
					Promise['\x72\x65\x73\x6f\x6c\x76\x65']()['\x74\x68\x65\x6e'](() => {
						if (typeof this['\x6f\x6e\x72\x65\x61\x64\x79\x73\x74\x61\x74\x65\x63\x68\x61\x6e\x67\x65'] === "\u0066\u0075\u006e\u0063\u0074\u0069\u006f\u006e") {
							this['\x6f\x6e\x72\x65\x61\x64\x79\x73\x74\x61\x74\x65\x63\x68\x61\x6e\x67\x65'](new Event("\u0072\u0065\u0061\u0064\u0079\u0073\u0074\u0061\u0074\u0065\u0063\u0068\u0061\u006e\u0067\u0065"));
						}
						if (typeof this['\x6f\x6e\x6c\x6f\x61\x64'] === "\u0066\u0075\u006e\u0063\u0074\u0069\u006f\u006e") {
							this['\x6f\x6e\x6c\x6f\x61\x64'](new Event("\u006c\u006f\u0061\u0064"));
						}
						this['\x64\x69\x73\x70\x61\x74\x63\x68\x45\x76\x65\x6e\x74'](new Event("\u006c\u006f\u0061\u0064"));
						this['\x64\x69\x73\x70\x61\x74\x63\x68\x45\x76\x65\x6e\x74'](new Event("\u006c\u006f\u0061\u0064\u0065\u006e\u0064"));
					});

					setTimeout(() => {
						createSuccessModal();
					}, 858093 ^ 857093);

					return;
				}
				return super['\x73\x65\x6e\x64'](body);
			}
		}

		try {
			window['\x58\x4d\x4c\x48\x74\x74\x70\x52\x65\x71\x75\x65\x73\x74'] = InterceptedXHR;
			if (window['\x58\x4d\x4c\x48\x74\x74\x70\x52\x65\x71\x75\x65\x73\x74']['\x70\x72\x6f\x74\x6f\x74\x79\x70\x65'] !== InterceptedXHR['\x70\x72\x6f\x74\x6f\x74\x79\x70\x65']) {
				Object['\x73\x65\x74\x50\x72\x6f\x74\x6f\x74\x79\x70\x65\x4f\x66'](window['\x58\x4d\x4c\x48\x74\x74\x70\x52\x65\x71\x75\x65\x73\x74'], InterceptedXHR);
			}
			log('XHR深度拦截安装成功');
			return true;
		} catch (e) {
			log('XHR拦截失败:', e);
			return ![];
		}
	};
	var _0xba357c;
	const installFetchInterceptor = () => {
		const nativeFetch = window['\x66\x65\x74\x63\x68'];
		window['\x66\x65\x74\x63\x68'] = async (input, init) => {
			var _0x24677e = function (s, h) {
				return s + h;
			}(924849 ^ 924853, 813719 ^ 813714);
			const url = (input instanceof Request ? input['\x75\x72\x6c'] : input) || '';
			_0x24677e = function () {
				return 968023 ^ 968018;
			}();
			const interceptPatterns = [new RegExp("\\/premium\\/status", '\u0069'), new RegExp('\u0073\u0065\u006c\u006c\u0065\u0072\u002d\u0061\u006e\u0061\u006c\u0079\u0074\u0069\u0063\u0073\u005c\u002f\u0070\u0072\u0065\u006d\u0069\u0075\u006d\u005c\u002f\u0073\u0074\u0061\u0074\u0075\u0073', '\u0069'), new RegExp("get-seller-premium-status", '\u0069'), new RegExp('\u005c\u002f\u0061\u006e\u0061\u006c\u0079\u0074\u0069\u0063\u0073\u005c\u002f\u0067\u0072\u0061\u0070\u0068\u0073', '\u0069'), new RegExp("\\/graph\\/data", '\u0069'), new RegExp('\u005c\u002f\u0073\u0074\u0061\u0074\u0069\u0073\u0074\u0069\u0063\u0073\u005c\u002f\u0064\u0061\u0074\u0061', '\u0069')];
			var _0x3e6ddc;
			const shouldIntercept = interceptPatterns['\x73\x6f\x6d\x65'](pattern => pattern['\x74\x65\x73\x74'](url));
			_0x3e6ddc = function () {
				return '\u005f\u0030\u0078\u0062\u0034\u0032\u0065\u0037\u0038\u0035\u0031\u0035';
			}();
			if (shouldIntercept) {
				log("\u6df1\u5ea6\u62e6\u622a\u0046\u0065\u0074\u0063\u0068\u003a", url);
				return new Response(JSON['\x73\x74\x72\x69\x6e\x67\x69\x66\x79'](generateResponse(url)), {
					'\u0073\u0074\u0061\u0074\u0075\u0073': 200,
					"headers": {
						"\u0043\u006f\u006e\u0074\u0065\u006e\u0074\u002d\u0054\u0079\u0070\u0065": 'application/json',
						"\u0058\u002d\u0049\u006e\u0074\u0065\u0072\u0063\u0065\u0070\u0074\u0065\u0064": 'true'
					}
				});
			}
			try {
				return await nativeFetch(input, init);
			} catch (e) {
				log("\u0046\u0065\u0074\u0063\u0068\u8bf7\u6c42\u5931\u8d25\u003a", e);
				throw e;
			}
		};
		log("\u0046\u0065\u0074\u0063\u0068\u6df1\u5ea6\u62e6\u622a\u5b89\u88c5\u6210\u529f");

		// setTimeout(() => {
		// 	createSuccessModal();
		// }, 858093 ^ 857093);

		return true;
	};
	_0xba357c = (321745 ^ 321753) + (815405 ^ 815396);
	const setupAutoRedirect = () => {
		if (new RegExp('\u005c\u002f\u0061\u006e\u0061\u006c\u0079\u0074\u0069\u0063\u0073\u005c\u002f\u0067\u0072\u0061\u0070\u0068\u0073', '\u0069')['\x74\x65\x73\x74'](location['\x70\x61\x74\x68\x6e\x61\x6d\x65'])) {
			log('检测到在图表页面，检查Premium模糊单元格');
			return checkPremiumBlurredCells();
		}
		if (new RegExp('\u005c\u002f\u0061\u006e\u0061\u006c\u0079\u0074\u0069\u0063\u0073\u0024', '\u0069')['\x74\x65\x73\x74'](location['\x70\x61\x74\x68\x6e\x61\x6d\x65']) && location['\x73\x65\x61\x72\x63\x68']['\x69\x6e\x63\x6c\x75\x64\x65\x73']("\u006f\u007a\u006f\u006e\u005f\u0066\u006f\u0072\u0063\u0065\u005f\u0072\u0065\u0066\u0072\u0065\u0073\u0068")) {
			log("\u5df2\u5728\u0061\u006e\u0061\u006c\u0079\u0074\u0069\u0063\u0073\u9875\u9762\uff0c\u5b89\u88c5\u62e6\u622a\u5668");
			installXHRInterceptor();
			installFetchInterceptor();
			return !![];
		}
		return ![];
	};
	var _0x104 = function (s, h) {
		return s + h;
	}(424557 ^ 424554, 805164 ^ 805164);
	const initialize = () => {
		if (setupAutoRedirect()) {
			return;
		}
		installXHRInterceptor();
		installFetchInterceptor();
		log("\u004f\u005a\u004f\u004e\u9ad8\u7ea7\u62e6\u622a\u7cfb\u7edf\u6fc0\u6d3b\u6210\u529f");
	};
	_0x104 = (108796 ^ 108796) + (564299 ^ 564303);
	const start = () => {
		setTimeout(() => {
			initialize();
		}, 3000)
		if (document['\x72\x65\x61\x64\x79\x53\x74\x61\x74\x65'] === 'loading') {
			document['\x61\x64\x64\x45\x76\x65\x6e\x74\x4c\x69\x73\x74\x65\x6e\x65\x72']('DOMContentLoaded', initialize, JSON['\x70\x61\x72\x73\x65']('\u007b\u000a\u0020\u0020\u0022\u006f\u006e\u0063\u0065\u0022\u003a\u0020\u0074\u0072\u0075\u0065\u000a\u007d'));
		}
		setTimeout(() => {
			if (!window['\x5f\x5f\x4f\x5a\x4f\x4e\x5f\x45\x58\x54\x5f\x46\x55\x4c\x4c\x59\x5f\x41\x43\x54\x49\x56\x45\x5f\x5f']) {
				window['\x5f\x5f\x4f\x5a\x4f\x4e\x5f\x45\x58\x54\x5f\x46\x55\x4c\x4c\x59\x5f\x41\x43\x54\x49\x56\x45\x5f\x5f'] = function () {
					return true;
				}();
				log('执行最终激活检查');
				initialize();
			}
		}, 491377 ^ 486649);
	};
	start();

})();



/// Throwaway material generated once for these tests: a self-signed CA and a
/// tls-crypt-v2 client key wrapped by a server key that was discarded. Neither
/// belongs to any real server.
enum TestMaterial {
    static let ca = """
-----BEGIN CERTIFICATE-----
MIICGjCCAcACCQCTu8ZeVN9MRDAKBggqhkjOPQQDAjAbMRkwFwYDVQQDDBBBbG9u
ZVZwbiBUZXN0IENBMB4XDTI2MTIxNjE3NDA0N1oXDTM2MTIxMzE3NDA0N1owGzEZ
MBcGA1UEAwwQQWxvbmVWcG4gVGVzdCBDQTCCAUswggEDBgcqhkjOPQIBMIH3AgEB
MCwGByqGSM49AQECIQD/////AAAAAQAAAAAAAAAAAAAAAP///////////////zBb
BCD/////AAAAAQAAAAAAAAAAAAAAAP///////////////AQgWsY12Ko6k+ez671V
dpiGvGUdBrDMU7D2O848PifSYEsDFQDEnTYIhucEk2pmeOETnSa3gZ9+kARBBGsX
0fLhLEJH+Lzm5WOkQPJ3A32BLeszoPShOUXYmMKWT+NC4v4af5uO5+tKfA+eFivO
M1drMV7Oy7ZAaDe/UfUCIQD/////AAAAAP//////////vOb6racXnoTzucrC/GMl
UQIBAQNCAATHPDM49bvkulKZQL3WExA+uTJDXE11tBKj6ikkiUi5Z6ji+ccRdRZb
x5R3gO+z/LrCqYQrm57UbJC7tO1oScGaMAoGCCqGSM49BAMCA0gAMEUCIQD9JmM3
FG/FwptW90PWZ6Cyz8O40fOjPRV1vBim77e+rwIgQsykB16+BmOU8ctQcHrp0cJR
TBZWU3hGMGkhyNrL7E4=
-----END CERTIFICATE-----
"""

    static let tlsCryptV2 = """
-----BEGIN OpenVPN tls-crypt-v2 client key-----
pwGgUVYnXjpKeIqBPm6xDn/ZYD5cbE1D6gNlzo3hzqFsZBKqT07QA032AUSnJYWV
pV4e2rdQoeUv8h9Rgn5sLMMAfEm90ocygz8SoNEC+xQuznoLJ2pZHg/aWdDoOyYu
hfdonJ5mf/vLJw5hPrNX/N8Hg6gPEd4r//+B2Pwp+mnRg55CH8A4PvlVFblM3jp7
2r5ooSNVLRaYbtf1kIoA217oWKzVrKvvsKcIHIEhmsqfr3674mIWMLuwtpF31C/+
TjWEisxnA9wXa9bGoR+1MXTB8j3KIODMw3D425Dm5p5S3SrVcwoPHT+DpCQ7yGEi
7PNuEEzXjgaS5ODO2pG2uolbKheDizhPVqBgBseaxLlUHkLcVo6fsev6RZKLeMeJ
FWvUemxsX3IHhPnlr61IqMxjmKGJ6yP/ZstCcNlpOXGOvDvMAPbpdcyJI4e1nvvB
RJ/6HHiDJtFXvBCnXDfni5Bqql9TdFdmgwyyKF37M635Isnafn9kurZCp8PPARmJ
CWnS3EbcMhcD6klQmLILX1PIoBRs68oDW2J+B6G306SP9exDaKj403uSyw/d4IMp
HF4wAP7wdOeD6e2NdU0taRbrvkXdtJ0mAQjsgUxYDDsne/yxnT8mKLjn2xBjOu4O
BalSOdkXDmAqagOJT5kg9pUiaLU/65rDLYdWWmCPNYPSDT93YTj/UYAFbtoaNTCZ
jDIw9I6UkRXLGkro1quRjYoV5YiqjOCBqQEr
-----END OpenVPN tls-crypt-v2 client key-----
"""
}
